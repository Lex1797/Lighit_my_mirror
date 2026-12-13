using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using System.Security.Cryptography;
using System.Text;

public class AdminSession
{
    [System.ComponentModel.DataAnnotations.Key] public string Hash { get; set; } = "";
    public string Csrf { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.UtcNow;
    public DateTime LastSeen { get; set; } = DateTime.UtcNow;
}
public static class Moderation
{
    public static async Task Authorize(HttpContext ctx, Database db)
    {
        if (ctx.Request.Path == "/api/v1/admin/auth") return;
        var raw = ctx.Request.Cookies["admin_session"];
        var s = raw is null ? null : await db.Set<AdminSession>().FindAsync(Rules.Hash(raw));
        if (s is null || s.LastSeen < DateTime.UtcNow.AddMinutes(-30) || s.Created < DateTime.UtcNow.AddHours(-8))
            throw new ApiError(401, "admin_session", "Войдите с паролем и кодом MFA.");
        if (ctx.Request.Method != "GET" && ctx.Request.Headers["X-CSRF-Token"] != s.Csrf) throw new ApiError(403, "csrf", "Обновите страницу.");
        s.LastSeen = DateTime.UtcNow; ctx.Items["admin"] = s;
    }
    public static void MapModeration(this WebApplication app)
    {
        app.MapPost("/api/v1/admin/auth", async (AdminLogin r, HttpContext ctx, Database db, IConfiguration config) =>
        {
            var hash = config["Moderator:PasswordHash"]; var secret = config["Moderator:TotpSecret"];
            if (string.IsNullOrWhiteSpace(hash) || string.IsNullOrWhiteSpace(secret) || secret.Length < 32) throw new ApiError(503, "admin_disabled", "Панель модерации не настроена.");
            var key = $"admin-login:{Rules.Hash(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown")}:{DateTime.UtcNow:yyyyMMddHH}:{DateTime.UtcNow.Minute / 15}";
            var quota = await db.Quotas.FindAsync(key);
            if (quota is null) { quota = new Quota { Key = key }; db.Quotas.Add(quota); }
            if (quota.Count >= 5) throw new ApiError(429, "admin_limit", "Повторите вход через 15 минут.");
            quota.Count++;
            var valid = r.Username == config["Moderator:Username"] &&
                new PasswordHasher<string>().VerifyHashedPassword(r.Username, hash, r.Password) != PasswordVerificationResult.Failed;
            var step = TotpStep(secret, r.Code);
            var used = await db.Quotas.FindAsync("admin-totp-used");
            if (!valid || step is null || (used?.Count ?? 0) >= step)
                return Results.Json(new { code = "admin_auth", message = "Неверные данные входа или код MFA." }, statusCode: 401);
            if (used is null) { used = new Quota { Key = "admin-totp-used" }; db.Quotas.Add(used); }
            used.Count = step.Value;
            var token = Rules.Token(); var session = new AdminSession { Hash = Rules.Hash(token), Csrf = Rules.Token() };
            db.Add(session);
            ctx.Response.Cookies.Append("admin_session", token, new CookieOptions { HttpOnly = true, Secure = !app.Environment.IsDevelopment(), SameSite = SameSiteMode.Strict, Path = "/", MaxAge = TimeSpan.FromHours(8) });
            db.Audits.Add(new Audit { Actor = Actor(config), ActorName = config["Moderator:Username"]!, Action = "moderator-login", Target = "moderator", Reason = "password-and-totp" });
            return Results.Ok(new { csrf = session.Csrf });
        });
        app.MapGet("/api/v1/admin/me", (HttpContext ctx) => new { csrf = ((AdminSession)ctx.Items["admin"]!).Csrf });
        app.MapPost("/api/v1/admin/logout", (HttpContext ctx, Database db) =>
        {
            db.Remove((AdminSession)ctx.Items["admin"]!); ctx.Response.Cookies.Delete("admin_session"); return Results.NoContent();
        });
        app.MapGet("/api/v1/admin/reports", async (string? state, Database db) =>
            await db.Reports.Where(r => state == null || r.State == state).OrderBy(r => r.Created).Take(50)
                .Select(r => new { r.Id, r.PhotoId, r.Reason, r.State, r.Created }).ToListAsync());
        app.MapGet("/api/v1/admin/reports/{id:guid}/image", async (Guid id, Database db, IConfiguration config, IWebHostEnvironment env) =>
        {
            var report = await db.Reports.FindAsync(id) ?? throw new ApiError(404, "not_found", "Жалоба недоступна.");
            var p = await db.Photos.FindAsync(report.PhotoId);
            if (p is null || p.Deleted is not null) throw new ApiError(404, "not_found", "Фото удалено.");
            var path = Path.Combine(Path.GetFullPath(config["Storage:Path"] ?? "private-photos", env.ContentRootPath), p.Id + ".jpg");
            return Results.File(path, "image/jpeg");
        });
        app.MapPost("/api/v1/admin/reports/{id:guid}/decision", async (Guid id, Decision r, Database db, IConfiguration config) =>
        {
            if (string.IsNullOrWhiteSpace(r.Reason) || r.Reason.Length > 1000) throw new ApiError(400, "reason", "Укажите основание решения до 1000 символов.");
            var report = await db.Reports.FindAsync(id) ?? throw new ApiError(404, "not_found", "Жалоба недоступна.");
            if (report.State != "pending") throw new ApiError(409, "already_decided", "По жалобе уже принято решение.");
            var photo = await db.Photos.FindAsync(report.PhotoId) ?? throw new ApiError(404, "not_found", "Фото недоступно.");
            switch (r.Action)
            {
                case "dismiss":
                    if (!photo.Published && photo.State == "review" && photo.Score is not null) photo.State = "ready";
                    break;
                case "hide":
                    photo.Published = false; photo.State = "review";
                    if (report.Reason == "minor")
                    {
                        var disputed = await db.Users.FindAsync(photo.UserId);
                        if (disputed is not null) disputed.AgeVerified = false;
                        foreach (var other in await db.Photos.Where(p => p.UserId == photo.UserId && p.Published).ToListAsync()) { other.Published = false; other.State = "review"; }
                    }
                    break;
                case "block":
                    var owner = await db.Users.FindAsync(photo.UserId);
                    if (owner is not null) { owner.Blocked = true; foreach (var p in await db.Photos.Where(p => p.UserId == owner.Id).ToListAsync()) { p.Published = false; p.State = "review"; }
                        foreach (var session in await db.Sessions.Where(s => s.UserId == owner.Id).ToListAsync()) db.Sessions.Remove(session); }
                    break;
                case "invalidate":
                    if (r.VoterId is null) throw new ApiError(400, "voter", "Нужен технический ID аккаунта голосовавшего.");
                    foreach (var vote in await db.Votes.Where(v => v.PhotoId == photo.Id && v.UserId == r.VoterId && v.Valid).ToListAsync())
                    { vote.Valid = false; vote.InvalidReason = r.Reason; }
                    break;
                default: throw new ApiError(400, "action", "Недопустимое действие.");
            }
            report.State = r.Action;
            db.Audits.Add(new Audit { Actor = Actor(config), ActorName = config["Moderator:Username"]!, Action = "report-" + r.Action, Target = report.Id.ToString(), Reason = r.Reason });
            return Results.NoContent();
        });
        app.MapGet("/api/v1/admin/audit", async (Database db) => await db.Audits.OrderByDescending(a => a.Created).Take(50).ToListAsync());
    }
    private static Guid Actor(IConfiguration config) => new(SHA256.HashData(Encoding.UTF8.GetBytes("moderator:" + config["Moderator:Username"])).AsSpan(0, 16));
    public static int? TotpStep(string secret, string code)
    {
        if (code.Length != 6 || code.Any(c => c is < '0' or > '9')) return null;
        var bytes = new List<byte>(); int buffer = 0, bits = 0;
        foreach (var c in secret.TrimEnd('=').ToUpperInvariant())
        {
            var n = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(c);
            if (n < 0) return null;
            buffer = (buffer << 5) | n; bits += 5;
            if (bits >= 8) { bits -= 8; bytes.Add((byte)(buffer >> bits)); }
        }
        var step = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
        for (var offset = -1; offset <= 1; offset++)
        {
            var message = BitConverter.GetBytes(step + offset); if (BitConverter.IsLittleEndian) Array.Reverse(message);
            var digest = HMACSHA1.HashData(bytes.ToArray(), message); var i = digest[^1] & 15;
            var binary = ((digest[i] & 127) << 24) | (digest[i + 1] << 16) | (digest[i + 2] << 8) | digest[i + 3];
            var expected = (binary % 1000000).ToString("D6");
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(code), Encoding.ASCII.GetBytes(expected))) return checked((int)(step + offset));
        }
        return null;
    }
}
public record AdminLogin(string Username, string Password, string Code);
public record Decision(string Action, string Reason, Guid? VoterId);
