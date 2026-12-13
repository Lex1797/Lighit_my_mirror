using Microsoft.EntityFrameworkCore;
using System.Net.Http.Json;

public sealed class AnalysisWorker(IServiceScopeFactory scopes, IHttpClientFactory clients, IConfiguration config, IWebHostEnvironment env) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await Tick(stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch { /* No sensitive payloads in logs; durable jobs are reclaimed after lease expiry. */ }
            await Task.Delay(TimeSpan.FromSeconds(2), stop);
        }
    }
    private string PathFor(Guid id) => Path.Combine(Path.GetFullPath(config["Storage:Path"] ?? "private-photos", env.ContentRootPath), id + ".jpg");
    private async Task Tick(CancellationToken stop)
    {
        Guid? jobId = null; Guid photoId = default;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Database>();
            await using var tx = await db.Database.BeginTransactionAsync(stop); await db.Lock();
            foreach (var deleted in await db.Photos.Where(p => p.Deleted != null && p.State != "deleted").ToListAsync(stop))
            {
                File.Delete(PathFor(deleted.Id)); deleted.State = "deleted";
                foreach (var j in await db.Jobs.Where(j => j.PhotoId == deleted.Id).ToListAsync(stop)) j.State = "cancelled";
            }
            foreach (var user in await db.Users.Where(u => u.Deleted != null && u.Deleted < DateTime.UtcNow.AddDays(-30)).ToListAsync(stop))
            {
                var photoIds = await db.Photos.Where(p => p.UserId == user.Id).Select(p => p.Id).ToListAsync(stop);
                foreach (var id in photoIds) File.Delete(PathFor(id));
                db.Reports.RemoveRange(await db.Reports.Where(r => r.UserId == user.Id || photoIds.Contains(r.PhotoId)).ToListAsync(stop));
                db.Votes.RemoveRange(await db.Votes.Where(v => v.UserId == user.Id || photoIds.Contains(v.PhotoId)).ToListAsync(stop));
                db.Photos.RemoveRange(await db.Photos.Where(p => p.UserId == user.Id).ToListAsync(stop));
                db.Receipts.RemoveRange(await db.Receipts.Where(r => r.Key.StartsWith(user.Id.ToString() + ":")).ToListAsync(stop));
                db.Quotas.RemoveRange(await db.Quotas.Where(q => q.Key.Contains(user.Id.ToString()) || q.Key.Contains(user.PhoneHash)).ToListAsync(stop));
                db.Users.Remove(user);
            }
            db.VoteAttempts.RemoveRange(await db.VoteAttempts.Where(a => a.Created < DateTime.UtcNow.AddMinutes(-10)).ToListAsync(stop));
            db.RateBans.RemoveRange(await db.RateBans.Where(b => b.Until < DateTime.UtcNow).ToListAsync(stop));
            db.Receipts.RemoveRange(await db.Receipts.Where(r => r.Created < DateTime.UtcNow.AddHours(-24)).ToListAsync(stop));
            db.Otps.RemoveRange(await db.Otps.Where(o => o.Expires < DateTime.UtcNow.AddDays(-1)).ToListAsync(stop));
            db.Sessions.RemoveRange(await db.Sessions.Where(s => s.Created < DateTime.UtcNow.AddDays(-30) || s.LastSeen < DateTime.UtcNow.AddDays(-7)).ToListAsync(stop));
            db.AdminSessions.RemoveRange(await db.AdminSessions.Where(s => s.LastSeen < DateTime.UtcNow.AddMinutes(-30) || s.Created < DateTime.UtcNow.AddHours(-8)).ToListAsync(stop));
            var job = await db.Jobs.Where(j => (j.State == "pending" || j.State == "running") && j.NextAttempt < DateTime.UtcNow)
                .OrderBy(j => j.NextAttempt).FirstOrDefaultAsync(stop);
            if (job is not null)
            {
                var p = await db.Photos.FindAsync([job.PhotoId], stop);
                if (p is null || p.Deleted is not null) job.State = "cancelled";
                else
                {
                    job.State = "running"; job.Attempts++; job.NextAttempt = DateTime.UtcNow.AddMinutes(10);
                    p.State = "analyzing"; p.Reason = "";
                    jobId = job.Id; photoId = p.Id;
                }
            }
            await db.SaveChangesAsync(stop); await tx.CommitAsync(stop);
        }
        if (jobId is null) return;
        InferenceResult? result = null; var reason = "inference_unavailable";
        if (config.GetValue<bool>("Inference:Enabled"))
        {
            try
            {
                if (config["Inference:Provider"] == "ollama")
                {
                    result = await QwenInference.Analyze(clients.CreateClient("inference"), config, await File.ReadAllBytesAsync(PathFor(photoId), stop), stop);
                }
                else
                {
                var url = config["Inference:Url"] ?? throw new InvalidOperationException();
                using var content = new MultipartFormDataContent();
                var image = new ByteArrayContent(await File.ReadAllBytesAsync(PathFor(photoId), stop));
                image.Headers.ContentType = new("image/jpeg"); content.Add(image, "file", "normalized.jpg");
                using var response = await clients.CreateClient("inference").PostAsync(url.TrimEnd('/') + "/analyze", content, stop);
                if (response.IsSuccessStatusCode) result = await response.Content.ReadFromJsonAsync<InferenceResult>(stop);
                }
                if (result is not null && (string.IsNullOrWhiteSpace(config["Inference:ExpectedModelVersion"]) ||
                    result.ModelVersion != config["Inference:ExpectedModelVersion"] || string.IsNullOrWhiteSpace(result.PreprocessingVersion)))
                { result = null; reason = "model_version_mismatch"; }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
            catch { reason = "inference_unavailable"; }
        }
        else reason = "model_not_configured";
        using var finalScope = scopes.CreateScope();
        var finalDb = finalScope.ServiceProvider.GetRequiredService<Database>();
        await using var finalTx = await finalDb.Database.BeginTransactionAsync(stop); await finalDb.Lock();
        var currentJob = await finalDb.Jobs.FindAsync([jobId.Value], stop);
        var photo = await finalDb.Photos.FindAsync([photoId], stop);
        if (currentJob is null || photo is null || photo.Deleted is not null || currentJob.State != "running") return;
        if (result?.Status == "accepted" && result.Score is >= 0 and <= 10 && result.FaceCount == 1 && result.ContentSafe && result.QualityOk)
        {
            photo.Score = result.Score; photo.ModelVersion = result.ModelVersion; photo.PreprocessingVersion = result.PreprocessingVersion;
            photo.State = "ready"; currentJob.State = "done";
        }
        else if (result?.Status is "rejected" or "review")
        {
            photo.State = result.Status; photo.Reason = AllowedReason(result.Reason); currentJob.State = "done";
        }
        else if (reason == "inference_unavailable" && currentJob.Attempts < 3)
        {
            photo.State = "queued"; currentJob.State = "pending";
            currentJob.NextAttempt = DateTime.UtcNow.AddSeconds(currentJob.Attempts == 1 ? 5 : 30);
        }
        else
        {
            photo.State = "error"; photo.Reason = reason; currentJob.State = "failed";
            var quota = await finalDb.Quotas.FindAsync([$"analysis:{photo.UserId}:{Rules.Day(photo.Created)}"], stop);
            if (quota is not null && quota.Count > 0) quota.Count--;
        }
        finalDb.Audits.Add(new Audit { Actor = Guid.Empty, Action = "analysis-" + photo.State, Target = photo.Id.ToString(), Reason = photo.Reason });
        await finalDb.SaveChangesAsync(stop); await finalTx.CommitAsync(stop);
    }
    private static string AllowedReason(string reason) => new[] { "lighting", "face_count", "quality", "unsafe", "ownership", "altered" }.Contains(reason) ? reason : "manual_review";
}
public record InferenceResult(string Status, decimal? Score, string Reason, string ModelVersion, string PreprocessingVersion, int FaceCount, bool ContentSafe, bool QualityOk);
