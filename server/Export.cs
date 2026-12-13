using System.IO.Compression;
using Microsoft.AspNetCore.DataProtection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
public static class Export
{
    public static void MapExport(this WebApplication app)
    {
        app.MapGet("/api/v1/me/export", async (HttpContext ctx, Database db, IConfiguration config, IWebHostEnvironment env, IDataProtectionProvider protection) =>
        {
            var user = (User)ctx.Items["user"]!;
            var session = (Session)ctx.Items["session"]!;
            if (session.Created < DateTime.UtcNow.AddMinutes(-5)) throw new ApiError(403, "reauthenticate", "Для выгрузки выйдите и повторно подтвердите вход по телефону.");
            var photos = await db.Photos.Where(p => p.UserId == user.Id && p.Deleted == null).ToListAsync();
            var ownVotes = await db.Votes.Where(v => v.UserId == user.Id).Select(v => new { v.Id, v.PhotoId, v.Season, v.Value, v.Valid, v.Created }).ToListAsync();
            var results = new List<object>();
            foreach (var photo in photos)
            {
                var groups = await db.Votes.Where(v => v.PhotoId == photo.Id && v.Valid).GroupBy(v => v.Season)
                    .Select(g => new { Season = g.Key, N = g.Count(), Sum = g.Sum(v => v.Value) }).ToListAsync();
                foreach (var g in groups) results.Add(new { photoId = photo.Id, season = g.Season, votes = g.N, sum = g.Sum, rating = photo.Score is null ? (decimal?)null : Rules.Rating(photo.Score.Value, g.N, g.Sum) });
            }
            var memory = new MemoryStream();
            using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
            {
                var profile = zip.CreateEntry("profile.json");
                using (var stream = profile.Open())
                {
                    await JsonSerializer.SerializeAsync(stream, new { user.Id, user.Alias, user.Birth, user.Terms, user.Created, phone = protection.CreateProtector("phone-v1").Unprotect(user.PhoneEncrypted),
                        photos = photos.Select(p => new { p.Id, p.State, p.Score, p.ModelVersion, p.PreprocessingVersion, p.Created, p.Published }), results, votes = ownVotes },
                        new JsonSerializerOptions(JsonSerializerDefaults.Web));
                }
                var basePath = Path.GetFullPath(config["Storage:Path"] ?? "private-photos", env.ContentRootPath);
                foreach (var p in photos)
                {
                    var path = Path.Combine(basePath, p.Id + ".jpg");
                    if (!File.Exists(path)) continue;
                    var entry = zip.CreateEntry("photos/" + p.Id + ".jpg", CompressionLevel.NoCompression);
                    using var stream = entry.Open(); using var input = File.OpenRead(path); await input.CopyToAsync(stream);
                }
            }
            memory.Position = 0;
            return Results.File(memory, "application/zip", "my-data.zip");
        });
    }
}
