using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
public class VoteAttempt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public DateTime Created { get; set; } = DateTime.UtcNow;
}
public class RateBan
{
    [Key] public Guid UserId { get; set; }
    public DateTime Until { get; set; }
}
public static class VoteRateLimit
{
    public static async Task Before(HttpContext ctx, Database db)
    {
        if (ctx.Request.Path != "/api/v1/votes" || ctx.Request.Method != "POST") return;
        var token = ctx.Request.Cookies["session"];
        if (token is null) return;
        await using var tx = await db.Database.BeginTransactionAsync(); await db.Lock();
        var s = await db.Sessions.FindAsync(Rules.Hash(token));
        if (s is null || s.Created < DateTime.UtcNow.AddDays(-30) || s.LastSeen < DateTime.UtcNow.AddDays(-7)) return;
        var ban = await db.Set<RateBan>().FindAsync(s.UserId);
        var now = DateTime.UtcNow;
        if (ban?.Until > now) throw new ApiError(429, "vote_rate", "Голосование временно ограничено на 10 минут из-за частых попыток.");
        var attempts = await db.Set<VoteAttempt>().CountAsync(a => a.UserId == s.UserId && a.Created > now.AddMinutes(-1));
        db.Add(new VoteAttempt { UserId = s.UserId });
        if (attempts >= 10)
        {
            if (ban is null) db.Add(new RateBan { UserId = s.UserId, Until = now.AddMinutes(10) });
            else ban.Until = now.AddMinutes(10);
        }
        await db.SaveChangesAsync(); await tx.CommitAsync();
        if (attempts >= 10) throw new ApiError(429, "vote_rate", "Голосование временно ограничено на 10 минут из-за частых попыток.");
    }
}
