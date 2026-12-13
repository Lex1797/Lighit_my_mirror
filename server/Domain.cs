using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;

public static class Rules
{
    public const string TermsVersion = "2026-11-24";
    public static DateTime Moscow(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow"));
    public static string Day(DateTime utc) => Moscow(utc).ToString("yyyy-MM-dd");
    public static string Season(DateTime utc) { var d = Moscow(utc); return $"{d.Year}-Q{(d.Month - 1) / 3 + 1}"; }
    public static int Age(DateOnly birth, DateOnly today) => today.Year - birth.Year - (birth > today.AddYears(-(today.Year - birth.Year)) ? 1 : 0);
    public static decimal Rating(decimal a, int n, int sum)
    {
        if (a < 0 || a > 10 || n < 0 || sum < 0 || sum > (long)n * 10) throw new ArgumentOutOfRangeException();
        return n == 0 ? a : Math.Clamp(a + Math.Clamp((decimal)n / (n + 20) * ((decimal)sum / n - a), -2, 2), 0, 10);
    }
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static string Token() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
}
public class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(64)] public string PhoneHash { get; set; } = "";
    public string PhoneEncrypted { get; set; } = "";
    public DateOnly Birth { get; set; }
    [MaxLength(60)] public string Alias { get; set; } = "";
    public string Terms { get; set; } = Rules.TermsVersion;
    public bool Blocked { get; set; }
    public DateTime? Deleted { get; set; }
    public bool AgeVerified { get; set; } = true;
    public DateTime Created { get; set; } = DateTime.UtcNow;
}
public class Session
{
    [Key] public string Hash { get; set; } = "";
    public Guid UserId { get; set; }
    public string Csrf { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.UtcNow;
    public DateTime LastSeen { get; set; } = DateTime.UtcNow;
}
public class Otp
{
    [Key] public string PhoneHash { get; set; } = "";
    public string CodeHash { get; set; } = "";
    public DateTime Expires { get; set; }
    public DateTime Sent { get; set; }
    public int Attempts { get; set; }
}
public class Photo
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string Hash { get; set; } = "";
    public string State { get; set; } = "uploaded";
    public string Reason { get; set; } = "";
    public decimal? Score { get; set; }
    public string ModelVersion { get; set; } = "";
    public string PreprocessingVersion { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.UtcNow;
    public bool Published { get; set; }
    public DateTime? Deleted { get; set; }
}
public class Vote
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid PhotoId { get; set; }
    public string Season { get; set; } = "";
    public int Value { get; set; }
    public bool Valid { get; set; } = true;
    public string InvalidReason { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.UtcNow;
}
public class Issue
{
    [Key] public string Hash { get; set; } = "";
    public Guid UserId { get; set; }
    public Guid PhotoId { get; set; }
    public string Season { get; set; } = "";
    public DateTime Expires { get; set; }
    public bool Used { get; set; }
}
public class Quota
{
    [Key] public string Key { get; set; } = "";
    public int Count { get; set; }
}
public class UserBlock
{
    public Guid UserId { get; set; }
    public Guid TargetId { get; set; }
}
public class Report
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid PhotoId { get; set; }
    public string Reason { get; set; } = "";
    public string State { get; set; } = "pending";
    public DateTime Created { get; set; } = DateTime.UtcNow;
}
public class Job
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PhotoId { get; set; }
    public string State { get; set; } = "pending";
    public int Attempts { get; set; }
    public DateTime NextAttempt { get; set; } = DateTime.UtcNow;
}
public class Receipt
{
    [Key] public string Key { get; set; } = "";
    public string BodyHash { get; set; } = "";
    public string Json { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.UtcNow;
}
public class Audit
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid Actor { get; set; }
    public string ActorName { get; set; } = "system";
    public string Action { get; set; } = "";
    public string Target { get; set; } = "";
    public string Reason { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.UtcNow;
}
