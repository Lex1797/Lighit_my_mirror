using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SkiaSharp;

if (args.Contains("--hash-admin-password"))
{
    var password = new StringBuilder();
    if (Console.IsInputRedirected) password.Append(Console.ReadLine());
    else { Console.Error.Write("Password: "); while (true) { var key = Console.ReadKey(true); if (key.Key == ConsoleKey.Enter) break; if (key.Key == ConsoleKey.Backspace) { if (password.Length > 0) password.Length--; } else if (!char.IsControl(key.KeyChar) && password.Length < 512) password.Append(key.KeyChar); } }
    if (password.Length < 14) throw new InvalidOperationException("Use at least 14 characters.");
    Console.WriteLine(new Microsoft.AspNetCore.Identity.PasswordHasher<string>().HashPassword("moderator", password.ToString()));
    return;
}
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<Database>(o => o.UseNpgsql(builder.Configuration.GetConnectionString("Database")));
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(builder.Environment.ContentRootPath, "private-keys"))).SetApplicationName("ImageRating");
builder.Services.AddHttpClient("inference", c => c.Timeout = TimeSpan.FromMinutes(8));
builder.Services.AddHttpClient("sms", c => c.Timeout = TimeSpan.FromSeconds(15));
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = 11 * 1024 * 1024);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 11 * 1024 * 1024);
builder.Services.AddHostedService<AnalysisWorker>();
var app = builder.Build();
if (args.Contains("--schema"))
{
    using var scope = app.Services.CreateScope();
    Console.WriteLine(scope.ServiceProvider.GetRequiredService<Database>().Database.GenerateCreateScript());
    return;
}
if (!app.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(app.Configuration["Security:PhoneHmacKey"]))
    throw new InvalidOperationException("Security:PhoneHmacKey is required.");
if (!app.Environment.IsDevelopment() && (app.Configuration.GetConnectionString("Database") ?? "").Contains("development-only"))
    throw new InvalidOperationException("Configure a private production database credential.");
var photosDirectory = Path.GetFullPath(app.Configuration["Storage:Path"] ?? "private-photos", app.Environment.ContentRootPath);
Directory.CreateDirectory(photosDirectory);
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    ctx.Response.Headers["Content-Security-Policy"] = "default-src 'self'; img-src 'self' blob:; style-src 'self'; script-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'self'; frame-ancestors 'none'";
    if (!ctx.Request.Path.StartsWithSegments("/api")) { await next(); return; }
    ctx.Response.Headers.CacheControl = "no-store";
    var originalBody = ctx.Response.Body;
    await using var buffered = new MemoryStream();
    ctx.Response.Body = buffered;
    try
    {
        var db = ctx.RequestServices.GetRequiredService<Database>();
        await VoteRateLimit.Before(ctx, db);
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Lock();
        await Seasons.CloseIfNeeded(db);
        var raw = ctx.Request.Cookies["session"];
        var session = raw is null ? null : await db.Sessions.FindAsync(Rules.Hash(raw));
        User? user = null;
        if (session is not null && session.Created > DateTime.UtcNow.AddDays(-30) && session.LastSeen > DateTime.UtcNow.AddDays(-7))
        {
            user = await db.Users.FindAsync(session.UserId);
            if (user is not null && !user.Blocked) { session.LastSeen = DateTime.UtcNow; ctx.Items["user"] = user; ctx.Items["session"] = session; }
        }
        var adminRoute = ctx.Request.Path.StartsWithSegments("/api/v1/admin");
        if (adminRoute) await Moderation.Authorize(ctx, db);
        var publicRoute = adminRoute || ctx.Request.Path == "/api/v1/config" || ctx.Request.Path == "/api/v1/auth/code" || ctx.Request.Path == "/api/v1/auth/verify";
        if (!publicRoute && user is null) throw new ApiError(401, "session_expired", "Войдите, чтобы продолжить.");
        if (user?.Blocked == true) throw new ApiError(403, "blocked", "Участие аккаунта ограничено.");
        if (!HttpMethods.IsGet(ctx.Request.Method) && !publicRoute &&
            (session is null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(session.Csrf), Encoding.UTF8.GetBytes(ctx.Request.Headers["X-CSRF-Token"].ToString()))))
            throw new ApiError(403, "csrf", "Обновите страницу и повторите действие.");
        if (!HttpMethods.IsGet(ctx.Request.Method))
        {
            var origin = ctx.Request.Headers.Origin.ToString();
            if (origin.Length > 0 && origin != $"{ctx.Request.Scheme}://{ctx.Request.Host}")
                throw new ApiError(403, "origin", "Источник запроса не разрешён.");
        }
        await next();
        if (ctx.Response.StatusCode == 400 && buffered.Length == 0) throw new ApiError(400, "invalid_request", "Проверьте формат полей запроса.");
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        buffered.Position = 0;
        ctx.Response.Body = originalBody;
        await buffered.CopyToAsync(originalBody);
    }
    catch (Exception ex)
    {
        ctx.Response.Body = originalBody;
        ctx.Response.Clear();
        ctx.Response.Headers.CacheControl = "no-store";
        var error = ex as ApiError;
        if (ex is BadHttpRequestException bad) error = new ApiError(bad.StatusCode, "invalid_request", bad.StatusCode == 413 ? "Файл превышает допустимый размер." : "Неверный формат запроса.");
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        ctx.Response.StatusCode = error?.Status ?? 503;
        if (ctx.Response.StatusCode is 429 or 503) ctx.Response.Headers["Retry-After"] = error?.Code == "vote_rate" ? "600" : "60";
        await ctx.Response.WriteAsJsonAsync(new { code = error?.Code ?? "temporarily_unavailable", message = error?.Message ?? "Сервис временно недоступен. Повторите позже.", field_errors = new { }, request_id = ctx.TraceIdentifier });
    }
    finally { ctx.Response.Body = originalBody; }
});
app.MapGet("/api/v1/config", (IConfiguration c, IWebHostEnvironment e) => new { name = c["Brand:Name"] ?? "Оценка образа", termsVersion = Rules.TermsVersion, development = e.IsDevelopment(), inferenceReady = c.GetValue<bool>("Inference:Enabled") });
app.MapPost("/api/v1/auth/code", async (CodeRequest r, HttpContext ctx, Database db, IDataProtectionProvider protection, IHttpClientFactory clients) =>
{
    var phone = Phone(r.Phone);
    var hash = PhoneHash(phone);
    var now = DateTime.UtcNow;
    var otp = await db.Otps.FindAsync(hash);
    if (otp is not null && otp.Sent > now.AddSeconds(-60)) throw new ApiError(429, "resend_limit", "Следующий код можно запросить через 60 секунд.");
    await Consume(db, $"sms:phone:{hash}:{now:yyyyMMddHH}", 5);
    var ip = Rules.Hash(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown");
    await Consume(db, $"sms:ip:{ip}:{now:yyyyMMddHH}", 20);
    var code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
    if (otp is null) { otp = new Otp { PhoneHash = hash }; db.Otps.Add(otp); }
    otp.CodeHash = PhoneHash("otp:" + hash + code); otp.Sent = now; otp.Expires = now.AddMinutes(5); otp.Attempts = 0;
    var dev = app.Environment.IsDevelopment() && app.Configuration.GetValue<bool>("Sms:AllowDevelopmentOtp");
    if (!dev)
    {
        var url = app.Configuration["Sms:Url"];
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https") throw new ApiError(503, "sms_unavailable", "Доставка SMS ещё не настроена.");
        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = JsonContent.Create(new { phone, code }) };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", app.Configuration["Sms:Token"]);
        using var response = await clients.CreateClient("sms").SendAsync(request);
        if (!response.IsSuccessStatusCode) throw new ApiError(503, "sms_unavailable", "Не удалось отправить SMS. Повторите позже.");
    }
    return Results.Ok(new { expires_in = 300, resend_after = 60, development_code = dev ? code : null });
});
app.MapPost("/api/v1/auth/verify", async (VerifyRequest r, HttpContext ctx, Database db, IDataProtectionProvider protection) =>
{
    var phone = Phone(r.Phone); var hash = PhoneHash(phone);
    var otp = await db.Otps.FindAsync(hash);
    if (otp is null || otp.Expires < DateTime.UtcNow || otp.Attempts >= 5)
        throw new ApiError(400, "invalid_code", "Код истёк или исчерпаны попытки. Запросите новый.");
    otp.Attempts++;
    if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(otp.CodeHash), Encoding.UTF8.GetBytes(PhoneHash("otp:" + hash + r.Code))))
        return Results.Json(new { code = "invalid_code", message = "Неверный код.", field_errors = new { code = "Проверьте код из SMS." } }, statusCode: 400);
    var user = await db.Users.SingleOrDefaultAsync(x => x.PhoneHash == hash);
    if (user is null)
    {
        var today = DateOnly.FromDateTime(Rules.Moscow(DateTime.UtcNow));
        if (r.Birth is null || r.Birth > today || Rules.Age(r.Birth.Value, today) < 16) throw new ApiError(400, "age", "Регистрация доступна с 16 лет.");
        if (!r.Accepted || r.TermsVersion != Rules.TermsVersion) throw new ApiError(400, "consent", "Примите актуальные правила и согласие на обработку.");
        if (string.IsNullOrWhiteSpace(r.Alias) || r.Alias.Trim().Length > 60) throw new ApiError(400, "alias", "Укажите псевдоним до 60 символов.");
        await Consume(db, $"registration:{Rules.Hash(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown")}:{Rules.Day(DateTime.UtcNow)}", 5);
        user = new User { PhoneHash = hash, PhoneEncrypted = protection.CreateProtector("phone-v1").Protect(phone), Birth = r.Birth.Value, Alias = r.Alias.Trim() };
        db.Users.Add(user);
    }
    if (user.Blocked) throw new ApiError(403, "blocked", "Участие аккаунта ограничено.");
    db.Otps.Remove(otp);
    var token = Rules.Token();
    var session = new Session { Hash = Rules.Hash(token), UserId = user.Id, Csrf = Rules.Token() };
    db.Sessions.Add(session);
    ctx.Response.Cookies.Append("session", token, new CookieOptions { HttpOnly = true, Secure = !app.Environment.IsDevelopment(), SameSite = SameSiteMode.Strict, Path = "/", MaxAge = TimeSpan.FromDays(30) });
    return Results.Ok(new { csrf = session.Csrf });
});
app.MapGet("/api/v1/me", (HttpContext ctx) =>
{
    var u = Current(ctx);
    return new { id = u.Id, alias = u.Alias, birth = u.Birth, publicAllowed = Adult(u), termsVersion = u.Terms, csrf = ((Session)ctx.Items["session"]!).Csrf };
});
app.MapPatch("/api/v1/me", async (AliasRequest r, HttpContext ctx, Database db) =>
{
    if (string.IsNullOrWhiteSpace(r.Alias) || r.Alias.Trim().Length > 60) throw new ApiError(400, "alias", "Псевдоним должен содержать от 1 до 60 символов.");
    Current(ctx).Alias = r.Alias.Trim();
    return Results.NoContent();
});
app.MapPost("/api/v1/auth/logout", (HttpContext ctx, Database db) =>
{
    db.Sessions.Remove((Session)ctx.Items["session"]!); ctx.Response.Cookies.Delete("session");
    return Results.NoContent();
});
app.MapGet("/api/v1/me/history", async (HttpContext ctx, Database db) =>
{
    var id = Current(ctx).Id;
    var photos = await db.Photos.Where(p => p.UserId == id && p.Deleted == null).OrderByDescending(p => p.Created).Take(50).ToListAsync();
    var results = new List<object>();
    foreach (var p in photos)
    {
        var seasons = await db.Votes.Where(v => v.PhotoId == p.Id).Select(v => v.Season).Distinct().ToListAsync();
        var createdSeason = Rules.Season(p.Created);
        if (!seasons.Contains(createdSeason)) seasons.Add(createdSeason);
        if (p.Published && !seasons.Contains(Rules.Season(DateTime.UtcNow))) seasons.Add(Rules.Season(DateTime.UtcNow));
        foreach (var season in seasons.OrderByDescending(x => x)) results.Add(await PhotoResult(db, p, season));
    }
    return Results.Ok(results);
});
app.MapPost("/api/v1/photos", async (HttpContext ctx, Database db) =>
{
    if (!ctx.Request.HasFormContentType) throw new ApiError(400, "file", "Выберите фотографию.");
    var form = await ctx.Request.ReadFormAsync();
    if (form["own_photo"] != "true") throw new ApiError(400, "ownership", "Подтвердите права на собственное фото.");
    var file = form.Files.GetFile("file");
    if (file is null || file.Length == 0) throw new ApiError(400, "file", "Выберите фотографию.");
    if (file.Length > 10 * 1024 * 1024) throw new ApiError(413, "file_size", "Максимальный размер — 10 МБ.");
    byte[] bytes;
    try
    {
        using var input = new MemoryStream();
        await file.CopyToAsync(input);
        bytes = Normalize(input.ToArray(), file.ContentType);
    }
    catch (ApiError) { throw; }
    catch { throw new ApiError(400, "decode", "Изображение повреждено или не поддерживается."); }
    {
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        var user = Current(ctx);
        return await Idempotent(ctx, db, hash, async () =>
        {
            var existing = await db.Photos.FirstOrDefaultAsync(p => p.UserId == user.Id && p.Hash == hash);
            if (existing is not null) return await PhotoResult(db, existing);
            if (await db.Jobs.CountAsync(j => j.State == "pending" || j.State == "running") >= 200)
                throw new ApiError(503, "queue_full", "Очередь заполнена. Повторите позже.");
            await Consume(db, $"analysis:{user.Id}:{Rules.Day(DateTime.UtcNow)}", 3);
            var photo = new Photo { UserId = user.Id, Hash = hash };
            db.Photos.Add(photo); db.Jobs.Add(new Job { PhotoId = photo.Id });
            await File.WriteAllBytesAsync(Path.Combine(photosDirectory, photo.Id + ".jpg"), bytes);
            return await PhotoResult(db, photo);
        });
    }
});
app.MapGet("/api/v1/photos/{id:guid}", async (Guid id, HttpContext ctx, Database db) =>
{
    var photo = await Owned(db, id, Current(ctx));
    return Results.Ok(await PhotoResult(db, photo));
});
app.MapGet("/api/v1/photos/{id:guid}/rating", async (Guid id, HttpContext ctx, Database db) => Results.Ok(await PhotoResult(db, await Owned(db, id, Current(ctx)))));
app.MapGet("/api/v1/photos/{id:guid}/image", async (Guid id, HttpContext ctx, Database db) =>
{
    await Accessible(db, id, Current(ctx));
    var path = Path.Combine(photosDirectory, id + ".jpg");
    if (!File.Exists(path)) throw new ApiError(404, "not_found", "Фото недоступно.");
    return Results.File(path, "image/jpeg");
});
app.MapPost("/api/v1/photos/{id:guid}/publish", async (Guid id, PublishRequest r, HttpContext ctx, Database db) =>
{
    var user = Current(ctx); RequireAdult(user);
    if (!r.Consent) throw new ApiError(400, "consent", "Подтвердите согласие на публикацию.");
    return await Idempotent(ctx, db, id + ":publish", async () =>
    {
        var p = await Owned(db, id, user);
        if (p.Score is null || p.State is not ("ready" or "hidden" or "published")) throw new ApiError(409, "state", "Публикация доступна после успешного анализа.");
        foreach (var old in await db.Photos.Where(x => x.UserId == user.Id && x.Published).ToListAsync()) { old.Published = false; old.State = "hidden"; }
        p.State = "published"; p.Published = true;
        db.Audits.Add(new Audit { Actor = user.Id, Action = "publish-consent-v1", Target = p.Id.ToString(), Reason = Rules.TermsVersion });
        return await PhotoResult(db, p);
    });
});
app.MapPost("/api/v1/photos/{id:guid}/hide", async (Guid id, HttpContext ctx, Database db) =>
{
    var p = await Owned(db, id, Current(ctx)); p.State = "hidden"; p.Published = false; return Results.NoContent();
});
app.MapDelete("/api/v1/photos/{id:guid}", async (Guid id, HttpContext ctx, Database db) =>
{
    var p = await Owned(db, id, Current(ctx)); p.Deleted = DateTime.UtcNow; p.State = "deleting"; p.Published = false;
    foreach (var j in await db.Jobs.Where(j => j.PhotoId == id).ToListAsync()) j.State = "cancelled";
    return Results.NoContent();
});
app.MapGet("/api/v1/feed", async (HttpContext ctx, Database db) =>
{
    var u = Current(ctx); RequireAdult(u);
    var season = Rules.Season(DateTime.UtcNow);
    var candidates = await db.Photos.Where(p => p.Published && p.Deleted == null && p.UserId != u.Id &&
        db.Users.Any(a => a.Id == p.UserId && !a.Blocked && a.AgeVerified) &&
        !db.Votes.Any(v => v.PhotoId == p.Id && v.UserId == u.Id) &&
        !db.Blocks.Any(b => b.UserId == u.Id && b.TargetId == p.UserId || b.TargetId == u.Id && b.UserId == p.UserId))
        .OrderBy(p => db.Issues.Count(i => i.PhotoId == p.Id && i.Season == season)).ThenBy(p => p.Id).Take(10).ToListAsync();
    var p = candidates.Count == 0 ? null : candidates[RandomNumberGenerator.GetInt32(candidates.Count)];
    var remaining = 30 - ((await db.Quotas.FindAsync($"votes:{u.Id}:{Rules.Day(DateTime.UtcNow)}"))?.Count ?? 0);
    if (p is null) return Results.Ok(new { item = (object?)null, remaining_today = remaining });
    var token = Rules.Token();
    db.Issues.Add(new Issue { Hash = Rules.Hash(token), UserId = u.Id, PhotoId = p.Id, Season = season, Expires = DateTime.UtcNow.AddMinutes(10) });
    var owner = await db.Users.FindAsync(p.UserId);
    return Results.Ok(new { item = new { photo_id = p.Id, user_id = p.UserId, alias = owner!.Alias, season_id = season, issue_token = token }, remaining_today = remaining });
});
app.MapPost("/api/v1/votes", async (VoteRequest r, HttpContext ctx, Database db) =>
{
    var u = Current(ctx); RequireAdult(u);
    if (r.Value is < 0 or > 10) throw new ApiError(400, "value", "Оценка — целое число от 0 до 10.");
    return await Idempotent(ctx, db, JsonSerializer.Serialize(r), async () =>
    {
        var issue = await db.Issues.FindAsync(Rules.Hash(r.IssueToken ?? ""));
        var now = DateTime.UtcNow;
        var p = await db.Photos.FindAsync(r.PhotoId);
        if (issue is null || issue.UserId != u.Id || issue.PhotoId != r.PhotoId || issue.Used || issue.Expires < now ||
            issue.Season != r.SeasonId || r.SeasonId != Rules.Season(now)) throw new ApiError(409, "issue_expired", "Карточка устарела. Загрузите следующую.");
        if (p is null || !p.Published || p.Deleted is not null || p.UserId == u.Id) throw new ApiError(409, "photo_unavailable", "Фото больше не доступно для голосования.");
        var owner = await db.Users.FindAsync(p.UserId);
        if (owner is null || owner.Blocked || !Adult(owner) || await db.Blocks.AnyAsync(b => b.UserId == u.Id && b.TargetId == p.UserId || b.UserId == p.UserId && b.TargetId == u.Id))
            throw new ApiError(403, "unavailable", "Голосование недоступно.");
        if (await db.Votes.AnyAsync(v => v.UserId == u.Id && v.PhotoId == p.Id)) throw new ApiError(409, "duplicate_vote", "Вы уже оценили это фото.");
        var count = await Consume(db, $"votes:{u.Id}:{Rules.Day(now)}", 30);
        var vote = new Vote { UserId = u.Id, PhotoId = p.Id, Value = r.Value, Season = r.SeasonId };
        db.Votes.Add(vote); issue.Used = true;
        return new { vote_id = vote.Id, value = vote.Value, remaining_today = 30 - count, request_key = ctx.Request.Headers["Idempotency-Key"].ToString() };
    });
});
app.MapGet("/api/v1/seasons/current", () => new { id = Rules.Season(DateTime.UtcNow), timezone = "Europe/Moscow", minimum_votes = 20 });
app.MapGet("/api/v1/seasons/{season}/ranking", async (string season, HttpContext ctx, Database db) =>
{
    RequireAdult(Current(ctx));
    var viewer = Current(ctx).Id;
    var currentSeason = Rules.Season(DateTime.UtcNow);
    var published = await db.Photos.Where(p => p.Published && p.Deleted == null && p.Score != null && db.Users.Any(u => u.Id == p.UserId && !u.Blocked) &&
        !db.Blocks.Any(b => b.UserId == viewer && b.TargetId == p.UserId || b.UserId == p.UserId && b.TargetId == viewer) &&
        (season == currentSeason || db.SeasonSnapshots.Any(s => s.PhotoId == p.Id && s.Season == season))).ToListAsync();
    var rows = new List<RankingRow>();
    foreach (var p in published)
    {
        var votes = await db.Votes.Where(v => v.PhotoId == p.Id && v.Season == season && v.Valid).ToListAsync();
        if (votes.Count < 20) continue;
        var user = await db.Users.FindAsync(p.UserId);
        if (user is null || !Adult(user)) continue;
        rows.Add(new RankingRow(p.Id, user.Alias, Rules.Rating(p.Score!.Value, votes.Count, votes.Sum(v => v.Value)), votes.Count, votes.Max(v => v.Created)));
    }
    return Results.Ok(rows.OrderByDescending(r => r.Rating).ThenByDescending(r => r.Votes).ThenBy(r => r.Reached).ThenBy(r => r.PhotoId).Take(50));
});
app.MapPost("/api/v1/reports", async (ReportRequest r, HttpContext ctx, Database db) =>
{
    var reasons = new[] { "foreign_photo", "minor", "unsafe", "name", "fraud", "other" };
    if (!reasons.Contains(r.Reason)) throw new ApiError(400, "reason", "Выберите причину жалобы.");
    var p = await Accessible(db, r.PhotoId, Current(ctx));
    var report = new Report { UserId = Current(ctx).Id, PhotoId = p.Id, Reason = r.Reason };
    db.Reports.Add(report);
    if (r.Reason == "unsafe") { p.Published = false; p.State = "review"; }
    return Results.Ok(new { id = report.Id, state = report.State });
});
app.MapPost("/api/v1/blocks", async (BlockRequest r, HttpContext ctx, Database db) =>
{
    var u = Current(ctx);
    if (r.UserId == u.Id || !await db.Users.AnyAsync(x => x.Id == r.UserId)) throw new ApiError(400, "target", "Пользователь недоступен.");
    if (!await db.Blocks.AnyAsync(b => b.UserId == u.Id && b.TargetId == r.UserId)) db.Blocks.Add(new UserBlock { UserId = u.Id, TargetId = r.UserId });
    return Results.NoContent();
});
app.MapDelete("/api/v1/me", async (HttpContext ctx, Database db) =>
{
    var u = Current(ctx);
    foreach (var p in await db.Photos.Where(p => p.UserId == u.Id).ToListAsync()) { p.Published = false; p.Deleted = DateTime.UtcNow; p.State = "deleting"; }
    foreach (var v in await db.Votes.Where(v => v.UserId == u.Id && v.Valid).ToListAsync()) { v.Valid = false; v.InvalidReason = "account-deletion"; }
    foreach (var s in await db.Sessions.Where(s => s.UserId == u.Id).ToListAsync()) db.Sessions.Remove(s);
    u.PhoneEncrypted = ""; u.Alias = ""; u.Blocked = true; u.Birth = DateOnly.MinValue; u.Deleted = DateTime.UtcNow;
    db.Audits.Add(new Audit { Actor = u.Id, Action = "account-delete-requested", Target = u.Id.ToString(), Reason = "owner" });
    ctx.Response.Cookies.Delete("session");
    return Results.NoContent();
});
app.MapExport();
app.MapModeration();
app.Map("/api/{**path}", () => Results.Json(new { code = "not_found", message = "Метод API не найден.", field_errors = new { }, request_id = "" }, statusCode: 404));
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = c => { if (c.File.Name == "sw.js") c.Context.Response.Headers.CacheControl = "no-cache"; } });
app.MapFallbackToFile("index.html");
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<Database>();
    await db.Database.EnsureCreatedAsync();
}
app.Run();

User Current(HttpContext ctx) => (User)ctx.Items["user"]!;
bool Adult(User u) => u.AgeVerified && Rules.Age(u.Birth, DateOnly.FromDateTime(Rules.Moscow(DateTime.UtcNow))) >= 18;
void RequireAdult(User u) { if (!Adult(u)) throw new ApiError(403, "private_only", "До 18 лет доступна только приватная оценка ИИ."); }
string Phone(string? phone)
{
    if (phone is null) throw new ApiError(400, "phone", "Укажите номер телефона.");
    var normalized = phone.Replace(" ", "").Replace("-", "").Replace("(", "").Replace(")", "");
    if (!System.Text.RegularExpressions.Regex.IsMatch(normalized, @"^\+[1-9][0-9]{7,14}$")) throw new ApiError(400, "phone", "Укажите телефон в международном формате, например +79991234567.");
    return normalized;
}
string PhoneHash(string phone)
{
    var key = app.Configuration["Security:PhoneHmacKey"] ?? "DEVELOPMENT-ONLY-CHANGE-BEFORE-DEPLOY";
    return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(phone)));
}
static async Task<int> Consume(Database db, string key, int limit)
{
    var q = await db.Quotas.FindAsync(key);
    if (q is null) { q = new Quota { Key = key }; db.Quotas.Add(q); }
    if (q.Count >= limit) throw new ApiError(429, "quota", "Лимит исчерпан. Повторите позже.");
    return ++q.Count;
}
static async Task<Photo> Owned(Database db, Guid id, User u) => await db.Photos.SingleOrDefaultAsync(p => p.Id == id && p.UserId == u.Id && p.Deleted == null) ?? throw new ApiError(404, "not_found", "Фото недоступно.");
static async Task<Photo> Accessible(Database db, Guid id, User u)
{
    var p = await db.Photos.SingleOrDefaultAsync(p => p.Id == id && p.Deleted == null);
    if (p is null) throw new ApiError(404, "not_found", "Фото недоступно.");
    if (p.UserId == u.Id) return p;
    var owner = await db.Users.FindAsync(p.UserId);
    if (!p.Published || owner is null || owner.Blocked || !u.AgeVerified || Rules.Age(u.Birth, DateOnly.FromDateTime(Rules.Moscow(DateTime.UtcNow))) < 18 ||
        await db.Blocks.AnyAsync(b => b.UserId == u.Id && b.TargetId == p.UserId || b.UserId == p.UserId && b.TargetId == u.Id))
        throw new ApiError(404, "not_found", "Фото недоступно.");
    return p;
}
static async Task<object> PhotoResult(Database db, Photo p, string? seasonId = null)
{
    var season = seasonId ?? Rules.Season(DateTime.UtcNow);
    var votes = await db.Votes.Where(v => v.PhotoId == p.Id && v.Season == season && v.Valid).ToListAsync();
    return new { id = p.Id, state = p.State, reason = p.Reason, ai = p.Score, model_version = p.ModelVersion, preprocessing_version = p.PreprocessingVersion,
        rating = p.Score is null ? (decimal?)null : Rules.Rating(p.Score.Value, votes.Count, votes.Sum(v => v.Value)),
        community = votes.Count == 0 ? (decimal?)null : (decimal)votes.Sum(v => v.Value) / votes.Count,
        votes = votes.Count, preliminary = votes.Count < 20, published = p.Published, created = p.Created, season };
}
static async Task<IResult> Idempotent(HttpContext ctx, Database db, string body, Func<Task<object>> action)
{
    var key = ctx.Request.Headers["Idempotency-Key"].ToString();
    if (!Guid.TryParse(key, out _)) throw new ApiError(400, "idempotency_key", "Нужен уникальный Idempotency-Key в формате UUID.");
    var scoped = $"{((User)ctx.Items["user"]!).Id}:{ctx.Request.Path}:{key}";
    var hash = Rules.Hash(body);
    var old = await db.Receipts.FindAsync(scoped);
    if (old is not null && old.Created > DateTime.UtcNow.AddHours(-24))
    {
        if (old.BodyHash != hash) throw new ApiError(409, "idempotency_conflict", "Ключ уже использован для другого запроса.");
        return Results.Content(old.Json, "application/json");
    }
    var result = await action();
    var json = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    if (old is null) db.Receipts.Add(new Receipt { Key = scoped, BodyHash = hash, Json = json });
    else { old.BodyHash = hash; old.Json = json; old.Created = DateTime.UtcNow; }
    return Results.Content(json, "application/json");
}
static byte[] Normalize(byte[] raw, string mime)
{
    var jpeg = raw.Length > 3 && raw[0] == 255 && raw[1] == 216 && raw[2] == 255;
    var png = raw.Length > 8 && raw.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
    var webp = raw.Length > 12 && Encoding.ASCII.GetString(raw, 0, 4) == "RIFF" && Encoding.ASCII.GetString(raw, 8, 4) == "WEBP";
    var expected = jpeg ? "image/jpeg" : png ? "image/png" : webp ? "image/webp" : "";
    if (expected.Length == 0 || mime != expected) throw new ApiError(400, "file_type", "Нужен настоящий JPEG, PNG или WebP с корректным MIME.");
    using var stream = new SKMemoryStream(raw);
    using var codec = SKCodec.Create(stream) ?? throw new ApiError(400, "decode", "Не удалось прочитать фото.");
    var info = codec.Info;
    if (info.Width is < 512 or > 4096 || info.Height is < 512 or > 4096 || (long)info.Width * info.Height > 16_000_000)
        throw new ApiError(400, "dimensions", "Стороны фото: 512–4096 пикселей, не более 16 Мп.");
    if (codec.FrameCount > 1) throw new ApiError(400, "animation", "Анимированные изображения не принимаются.");
    using var srgb = SKColorSpace.CreateSrgb();
    var pixelInfo = new SKImageInfo(info.Width, info.Height, SKColorType.Rgba8888, SKAlphaType.Premul, srgb);
    using var bitmap = new SKBitmap(pixelInfo);
    if (codec.GetPixels(pixelInfo, bitmap.GetPixels()) != SKCodecResult.Success) throw new ApiError(400, "decode", "Изображение повреждено.");
    var origin = codec.EncodedOrigin;
    var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
    var width = swap ? info.Height : info.Width;
    var height = swap ? info.Width : info.Height;
    using var normalized = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque, srgb));
    using (var canvas = new SKCanvas(normalized))
    {
        canvas.Clear(SKColors.White);
        switch (origin)
        {
            case SKEncodedOrigin.TopRight: canvas.Translate(width, 0); canvas.Scale(-1, 1); break;
            case SKEncodedOrigin.BottomRight: canvas.Translate(width, height); canvas.RotateDegrees(180); break;
            case SKEncodedOrigin.BottomLeft: canvas.Translate(0, height); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.LeftTop: canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.RightTop: canvas.Translate(width, 0); canvas.RotateDegrees(90); break;
            case SKEncodedOrigin.RightBottom: canvas.Translate(width, height); canvas.RotateDegrees(90); canvas.Scale(-1, 1); break;
            case SKEncodedOrigin.LeftBottom: canvas.Translate(0, height); canvas.RotateDegrees(270); break;
        }
        canvas.DrawBitmap(bitmap, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
    }
    using var image = SKImage.FromBitmap(normalized);
    using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 90);
    return encoded.ToArray();
}
public record CodeRequest(string Phone);
public record VerifyRequest(string Phone, string Code, DateOnly? Birth, string Alias, bool Accepted, string TermsVersion);
public record AliasRequest(string Alias);
public record PublishRequest(bool Consent);
public record VoteRequest(Guid PhotoId, string SeasonId, string IssueToken, int Value);
public record ReportRequest(Guid PhotoId, string Reason);
public record BlockRequest(Guid UserId);
public record RankingRow(Guid PhotoId, string Alias, decimal Rating, int Votes, DateTime Reached);
public class ApiError(int status, string code, string message) : Exception(message) { public int Status => status; public string Code => code; }
