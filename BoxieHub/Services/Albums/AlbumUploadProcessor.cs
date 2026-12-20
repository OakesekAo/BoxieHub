using System.Text.Json;
using BoxieHub.Data;
using BoxieHub.Models;
using BoxieHub.Models.BoxieCloud;
using BoxieHub.Services.BoxieCloud;
using BoxieHub.Services.Family;
using BoxieHub.Services.Storage;
using Microsoft.EntityFrameworkCore;

namespace BoxieHub.Services.Albums;

/// <summary>
/// Single-host durable album worker. Applying is an uncertainty boundary: a restart
/// there requires inspection, never another PATCH. Transcoding only performs reads.
/// </summary>
public class AlbumUploadProcessor(IServiceScopeFactory scopes, ILogger<AlbumUploadProcessor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
                await using var db = await factory.CreateDbContextAsync(stoppingToken);
                var cutoff = DateTimeOffset.UtcNow.AddSeconds(-10);
                var ids = await db.AlbumUploads.Where(j =>
                    j.Status == AlbumUploadStatus.Pending || j.Status == AlbumUploadStatus.Staging || j.Status == AlbumUploadStatus.Applying ||
                    (j.Status == AlbumUploadStatus.Transcoding && j.Modified < cutoff))
                    .OrderBy(j => j.Created).Select(j => j.Id).Take(10).ToListAsync(stoppingToken);
                foreach (var id in ids) await ProcessAsync(id, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Album worker polling failed"); }
            try { await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    public async Task ProcessAsync(int id, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var services = scope.ServiceProvider;
        var factory = services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync(ct);
        var job = await db.AlbumUploads.SingleOrDefaultAsync(j => j.Id == id, ct);
        if (job == null || !job.IsActive) return;
        if (job.Status == AlbumUploadStatus.Applying)
        {
            SetStatus(job, AlbumUploadStatus.NeedsReview, "The cloud update was interrupted. Check the Tonie's chapters before starting another upload.");
            await db.SaveChangesAsync(ct);
            return;
        }
        try
        {
            var cloud = services.GetRequiredService<IBoxieCloudClient>();
            var credentials = services.GetRequiredService<ITonieCredentialService>();
            var family = services.GetRequiredService<IFamilyService>();
            var albumService = services.GetRequiredService<IAlbumService>();
            var tonies = services.GetRequiredService<ITonieService>();
            if (!await AlbumUploadService.HasTonieAccessAsync(db, job.UserId, job.HouseholdId, job.TonieId, ct))
                throw new WorkflowException("Household access is no longer available.");
            if (job.FamilyProfileId.HasValue)
                await family.ValidateSelectionAsync(job.UserId, job.FamilyProfileId.Value, job.AlbumId, job.HouseholdId, job.TonieId, ct);
            var (username, password) = await credentials.GetUnprotectedCredentialsAsync(job.UserId);
            if (job.Status == AlbumUploadStatus.Transcoding)
            {
                using var polling = await TonieMutationGate.EnterAsync(job.HouseholdId, job.TonieId, ct);
                await db.Entry(job).ReloadAsync(ct);
                if (job.Status != AlbumUploadStatus.Transcoding) return;
                await CheckTranscodingAsync(db, job, tonies, ct);
                return;
            }
            await db.Entry(job).ReloadAsync(ct);
            if (job.CancelRequested)
            {
                SetStatus(job, AlbumUploadStatus.Cancelled, "Cancelled before changing the Tonie.");
                await db.SaveChangesAsync(ct);
                return;
            }
            var album = await albumService.GetAlbumAsync(job.UserId, job.AlbumId, ct);
            ValidateSnapshot(album, job);
            SetStatus(job, AlbumUploadStatus.Staging, "Preparing all album tracks");
            await db.SaveChangesAsync(ct);
            var tracks = job.Tracks;
            for (var i = 0; i < tracks.Count; i++)
            {
                await db.Entry(job).ReloadAsync(ct);
                if (job.CancelRequested)
                {
                    SetStatus(job, AlbumUploadStatus.Cancelled, "Cancelled before changing the Tonie.");
                    await db.SaveChangesAsync(ct);
                    return;
                }
                if (tracks[i].CloudFileId == null)
                {
                    var track = tracks[i];
                    var item = await db.MediaLibraryItems.AsNoTracking().Include(m => m.FileUpload)
                        .SingleOrDefaultAsync(m => m.Id == track.LibraryItemId && m.UserId == job.UserId && m.FileUploadId == track.FileId, ct)
                        ?? throw new WorkflowException("An album track is no longer available.");
                    var file = item.FileUpload ?? throw new WorkflowException("An album audio file is missing.");
                    await using var stream = file.Data != null ? new MemoryStream(file.Data) :
                        !string.IsNullOrEmpty(file.StoragePath) ? await services.GetRequiredService<IFileStorageService>()
                            .DownloadFileAsync(file.StoragePath, file.UserStorageAccountId, ct) :
                        throw new WorkflowException("An album audio file is missing.");
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromMinutes(10));
                    var cloudId = await cloud.StageAudioAsync(username, password, stream, timeout.Token);
                    if (string.IsNullOrWhiteSpace(cloudId)) throw new WorkflowException("Cloud staging did not return a file reference.");
                    await db.Entry(job).ReloadAsync(ct);
                    if (job.CancelRequested)
                    {
                        SetStatus(job, AlbumUploadStatus.Cancelled, "Cancelled before changing the Tonie.");
                        await db.SaveChangesAsync(ct);
                        return;
                    }
                    tracks[i] = track with { CloudFileId = cloudId };
                    job.TracksJson = JsonSerializer.Serialize(tracks);
                    job.Progress = 5 + (int)(65.0 * (i + 1) / tracks.Count);
                    job.Message = $"Prepared {i + 1} of {tracks.Count} tracks";
                    job.Modified = DateTimeOffset.UtcNow;
                    job.Revision = Guid.NewGuid();
                    await db.SaveChangesAsync(ct);
                }
            }
            // Recheck everything immediately before crossing the cloud mutation boundary.
            using var mutation = await TonieMutationGate.EnterAsync(job.HouseholdId, job.TonieId, ct);
            album = await albumService.GetAlbumAsync(job.UserId, job.AlbumId, ct);
            ValidateSnapshot(album, job);
            if (!await AlbumUploadService.HasTonieAccessAsync(db, job.UserId, job.HouseholdId, job.TonieId, ct))
                throw new WorkflowException("Household access is no longer available.");
            if (job.FamilyProfileId.HasValue)
                await family.ValidateSelectionAsync(job.UserId, job.FamilyProfileId.Value, job.AlbumId, job.HouseholdId, job.TonieId, ct);
            var current = await tonies.GetCreativeTonieDetailsAsync(job.UserId, job.HouseholdId, job.TonieId, true, ct);
            if (AlbumUploadService.ContentFingerprint(current) != AlbumUploadService.ChapterFingerprint(job.BeforeChapters))
                throw new WorkflowException("The Tonie changed after confirmation. Review a new upload.");
            AlbumUploadService.ValidateCapacity(album, current, job.Mode);
            await db.Entry(job).ReloadAsync(ct);
            if (job.CancelRequested)
            {
                SetStatus(job, AlbumUploadStatus.Cancelled, "Cancelled before changing the Tonie.");
                await db.SaveChangesAsync(ct);
                return;
            }
            var chapters = job.Mode == AlbumUploadMode.Append ? job.BeforeChapters : [];
            var offset = chapters.Count;
            chapters.AddRange(tracks.Select(t => new ChapterDto { Id = t.ChapterId, Title = t.Title, Seconds = t.Seconds, File = t.CloudFileId }));
            SetStatus(job, AlbumUploadStatus.Applying, "Updating the Tonie's chapter list", 75);
            await db.SaveChangesAsync(ct);
            // Tonie Cloud assigns chapter IDs. Persist its response before polling.
            var updated = await cloud.PatchCreativeTonieAsync(username, password, job.HouseholdId, job.TonieId, current.Name, chapters, ct);
            await ChapterIdentityReconciliation.ApplyAsync(db, job.HouseholdId, job.TonieId, chapters, updated, ct);
            if (updated.Chapters == null || updated.Chapters.Count != chapters.Count ||
                updated.Chapters.Skip(offset).Select(c => c.Title).SequenceEqual(tracks.Select(t => t.Title)) == false ||
                updated.Chapters.Any(c => string.IsNullOrWhiteSpace(c.Id)))
                throw new WorkflowException("The cloud returned an unexpected chapter list.");
            tracks = tracks.Select((t, i) => t with { ChapterId = updated.Chapters[offset + i].Id }).ToList();
            job.TracksJson = JsonSerializer.Serialize(tracks);
            SetStatus(job, AlbumUploadStatus.Transcoding, "Waiting for Tonie Cloud to finish processing", 85);
            await db.SaveChangesAsync(ct);
            await CheckTranscodingAsync(db, job, tonies, ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A cancellation or another worker won. Do not cross the mutation boundary.
            logger.LogInformation("Album upload {JobId} changed during processing", id);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Durable state is recovered on startup. Never convert a possibly applied PATCH to Pending.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Album upload {JobId} failed in {Status}", id, job.Status);
            var uncertain = job.Status is AlbumUploadStatus.Applying or AlbumUploadStatus.Transcoding;
            SetStatus(job, uncertain ? AlbumUploadStatus.NeedsReview : AlbumUploadStatus.Failed,
                uncertain ? "Check this Tonie's chapters. The cloud update may have succeeded; it will not be repeated automatically."
                : ex is WorkflowException ? ex.Message : "Could not prepare this album. Try again after checking your connection.");
            try { await db.SaveChangesAsync(CancellationToken.None); }
            catch (DbUpdateConcurrencyException) { /* Cancellation took precedence. */ }
        }
    }

    private static void ValidateSnapshot(Album album, AlbumUpload job)
    {
        var tracks = album.Tracks.OrderBy(t => t.Position).Select(t =>
            (t.MediaLibraryItemId, t.MediaLibraryItem.FileUploadId, t.MediaLibraryItem.Title, t.MediaLibraryItem.DurationSeconds));
        if (album.Revision != job.AlbumRevision || !tracks.SequenceEqual(job.Tracks.Select(t => (t.LibraryItemId, t.FileId, t.Title, t.Seconds))))
            throw new WorkflowException("This album changed after confirmation. Review a new upload.");
    }

    private static async Task CheckTranscodingAsync(ApplicationDbContext db, AlbumUpload job, ITonieService tonies, CancellationToken ct)
    {
        var current = await tonies.GetCreativeTonieDetailsAsync(job.UserId, job.HouseholdId, job.TonieId, true, ct);
        if (current.TranscodingErrors?.Count > 0) throw new WorkflowException("Tonie Cloud reported an audio processing error.");
        var tracks = job.Tracks;
        if (tracks.Any(t => current.Chapters?.All(c => c.Id != t.ChapterId) != false))
            throw new WorkflowException("Some uploaded chapters could not be confirmed.");
        if (current.Transcoding || current.Chapters!.Any(c => c.Transcoding))
        {
            if (DateTimeOffset.UtcNow - job.Created > TimeSpan.FromMinutes(30))
                throw new WorkflowException("Processing has taken longer than expected.");
            job.Modified = DateTimeOffset.UtcNow;
            job.Revision = Guid.NewGuid();
            await db.SaveChangesAsync(ct);
            return;
        }
        if (job.Mode == AlbumUploadMode.Replace)
        {
            var old = await db.MediaLibraryUsages.Where(u => u.TonieId == job.TonieId && u.HouseholdId == job.HouseholdId &&
                u.MediaLibraryItem!.UserId == job.UserId).ToListAsync(ct);
            db.MediaLibraryUsages.RemoveRange(old);
        }
        foreach (var track in tracks)
        {
            if (!await db.MediaLibraryUsages.AnyAsync(u => u.ChapterId == track.ChapterId && u.TonieId == job.TonieId &&
                u.HouseholdId == job.HouseholdId && u.MediaLibraryItemId == track.LibraryItemId, ct))
            {
                var item = await db.MediaLibraryItems.SingleOrDefaultAsync(m => m.Id == track.LibraryItemId && m.UserId == job.UserId, ct);
                if (item == null) continue;
                item.UseCount++;
                item.LastUsed = DateTimeOffset.UtcNow;
                db.MediaLibraryUsages.Add(new MediaLibraryUsage
                {
                    MediaLibraryItemId = item.Id, TonieId = job.TonieId, HouseholdId = job.HouseholdId,
                    TonieName = job.TonieName, ChapterId = track.ChapterId, ChapterTitle = track.Title
                });
            }
        }
        SetStatus(job, AlbumUploadStatus.Completed, "Album ready in Tonie Cloud. Sync your Toniebox to listen.", 100);
        await db.SaveChangesAsync(ct);
    }

    private static void SetStatus(AlbumUpload job, AlbumUploadStatus status, string message, int? progress = null)
    {
        job.Status = status;
        job.Message = message;
        job.Revision = Guid.NewGuid();
        job.Modified = DateTimeOffset.UtcNow;
        if (progress.HasValue) job.Progress = progress.Value;
        if (!job.IsActive) job.Completed = DateTimeOffset.UtcNow;
    }
}
