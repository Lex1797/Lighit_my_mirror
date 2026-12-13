using Microsoft.EntityFrameworkCore;
public class Database(DbContextOptions<Database> options) : DbContext(options)
{
    public DbSet<VoteAttempt> VoteAttempts => Set<VoteAttempt>();
    public DbSet<RateBan> RateBans => Set<RateBan>();
    public DbSet<SeasonCursor> SeasonCursors => Set<SeasonCursor>();
    public DbSet<SeasonSnapshot> SeasonSnapshots => Set<SeasonSnapshot>();
    public DbSet<AdminSession> AdminSessions => Set<AdminSession>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<Otp> Otps => Set<Otp>();
    public DbSet<Photo> Photos => Set<Photo>();
    public DbSet<Vote> Votes => Set<Vote>();
    public DbSet<Issue> Issues => Set<Issue>();
    public DbSet<Quota> Quotas => Set<Quota>();
    public DbSet<UserBlock> Blocks => Set<UserBlock>();
    public DbSet<Report> Reports => Set<Report>();
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<Receipt> Receipts => Set<Receipt>();
    public DbSet<Audit> Audits => Set<Audit>();
    protected override void OnModelCreating(ModelBuilder m)
    {
        m.Entity<SeasonSnapshot>().HasKey(x => new { x.PhotoId, x.Season });
        m.Entity<SeasonSnapshot>().HasOne<Photo>().WithMany().HasForeignKey(x => x.PhotoId).OnDelete(DeleteBehavior.Cascade);
        m.Entity<SeasonSnapshot>().Property(x => x.Ai).HasPrecision(10, 6);
        m.Entity<SeasonSnapshot>().Property(x => x.Rating).HasPrecision(10, 6);
        m.Entity<User>().HasIndex(x => x.PhoneHash).IsUnique();
        m.Entity<Vote>().HasIndex(x => new { x.UserId, x.PhotoId }).IsUnique();
        m.Entity<UserBlock>().HasKey(x => new { x.UserId, x.TargetId });
        m.Entity<Photo>().Property(x => x.Score).HasPrecision(10, 6);
        m.Entity<Photo>().HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        m.Entity<Vote>().HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        m.Entity<Vote>().HasOne<Photo>().WithMany().HasForeignKey(x => x.PhotoId).OnDelete(DeleteBehavior.Restrict);
        m.Entity<Session>().HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        m.Entity<Issue>().HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        m.Entity<Issue>().HasOne<Photo>().WithMany().HasForeignKey(x => x.PhotoId).OnDelete(DeleteBehavior.Cascade);
        m.Entity<Report>().HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        m.Entity<Report>().HasOne<Photo>().WithMany().HasForeignKey(x => x.PhotoId).OnDelete(DeleteBehavior.Restrict);
        m.Entity<UserBlock>().HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        m.Entity<UserBlock>().HasOne<User>().WithMany().HasForeignKey(x => x.TargetId).OnDelete(DeleteBehavior.Cascade);
        m.Entity<Job>().HasOne<Photo>().WithMany().HasForeignKey(x => x.PhotoId).OnDelete(DeleteBehavior.Cascade);
        m.Entity<Photo>().ToTable(t => t.HasCheckConstraint("score_range", "\"Score\" IS NULL OR \"Score\" BETWEEN 0 AND 10"));
        m.Entity<Vote>().ToTable(t => t.HasCheckConstraint("vote_range", "\"Value\" BETWEEN 0 AND 10"));
    }
    public async Task Lock() => await Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(79001001)");
}
