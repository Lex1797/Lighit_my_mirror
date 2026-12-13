var count = 0;
void Check(bool ok, string name) { if (!ok) throw new Exception(name); count++; }
Check(Rules.Rating(7, 0, 0) == 7, "N=0");
Check(Rules.Rating(7, 20, 180) == 8, "smoothing");
Check(Rules.Rating(7, 100, 0) == 5, "negative cap");
Check(Math.Abs(Rules.Rating(9, 100, 1000) - 9.833333m) < .000001m, "high range");
Check(Math.Round(8.25m, 1, MidpointRounding.AwayFromZero) == 8.3m, "half up");
Check(Rules.Season(new DateTime(2026, 3, 31, 20, 59, 59, DateTimeKind.Utc)) == "2026-Q1", "quarter before Moscow midnight");
Check(Rules.Season(new DateTime(2026, 3, 31, 21, 0, 0, DateTimeKind.Utc)) == "2026-Q2", "quarter at Moscow midnight");
Check(Rules.Day(new DateTime(2026, 11, 23, 21, 0, 0, DateTimeKind.Utc)) == "2026-11-24", "Moscow quota day");
Check(Rules.Age(new DateOnly(2010, 11, 25), new DateOnly(2026, 11, 24)) == 15, "under 16");
Check(Rules.Age(new DateOnly(2008, 11, 24), new DateOnly(2026, 11, 24)) == 18, "18th birthday");
for (decimal a = 0; a <= 10; a += .125m)
foreach (var n in new[] { 0, 1, 2, 19, 20, 21, 100, 1000 })
for (var c = 0; c <= 10; c++)
{
    var r = Rules.Rating(a, n, c * n);
    Check(r is >= 0 and <= 10 && Math.Abs(r - a) <= 2, "rating invariant");
    if (n > 0) Check(Rules.Rating(a, n, Math.Min(n * 10, c * n + 1)) >= r, "monotonicity");
}
var original = Rules.Rating(7, 21, 190);
var annulled = Rules.Rating(7, 20, 180);
Check(annulled == 8 && original > annulled, "annulment recomputation");
Console.WriteLine($"Passed {count} domain assertions.");
