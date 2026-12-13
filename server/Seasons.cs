using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
public class SeasonCursor
{
    [Key] public int Id { get; set; } = 1;
    public string Current { get; set; } = "";
}
public class SeasonSnapshot
{
    public Guid PhotoId { get; set; }
    public string Season { get; set; } = "";
    public decimal Ai { get; set; }
    public decimal Rating { get; set; }
    public int Votes { get; set; }
    public int Sum { get; set; }
    public DateTime Closed { get; set; }
}
public static class Seasons
{
    // Caller holds the transaction advisory lock. Unique composite keys make closing repeatable.
    public static async Task CloseIfNeeded(Database db)
    {
        var current = Rules.Season(DateTime.UtcNow);
        var cursor = await db.Set<SeasonCursor>().FindAsync(1);
        if (cursor is null) { db.Add(new SeasonCursor { Current = current }); return; }
        if (cursor.Current == current) return;
        foreach (var p in await db.Photos.Where(p => p.Published && p.Deleted == null && p.Score != null).ToListAsync())
        {
            if (await db.Set<SeasonSnapshot>().FindAsync(p.Id, cursor.Current) is not null) continue;
            var votes = await db.Votes.Where(v => v.PhotoId == p.Id && v.Season == cursor.Current && v.Valid).ToListAsync();
            db.Add(new SeasonSnapshot { PhotoId = p.Id, Season = cursor.Current, Ai = p.Score!.Value,
                Votes = votes.Count, Sum = votes.Sum(v => v.Value), Rating = Rules.Rating(p.Score.Value, votes.Count, votes.Sum(v => v.Value)), Closed = DateTime.UtcNow });
        }
        db.Audits.Add(new Audit { Actor = Guid.Empty, Action = "season-closed", Target = cursor.Current, Reason = current });
        cursor.Current = current;
    }
}
