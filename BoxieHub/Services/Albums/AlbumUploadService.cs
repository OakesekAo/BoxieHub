using System.Text.Json;
using BoxieHub.Data;
using BoxieHub.Models;
using BoxieHub.Models.BoxieCloud;
using BoxieHub.Services.Family;
using Microsoft.EntityFrameworkCore;

namespace BoxieHub.Services.Albums;

public interface IAlbumUploadService
{
    Task<AlbumUploadPreview> PreviewAsync(string userId, int albumId, string householdId, string tonieId, AlbumUploadMode mode, int? profileId = null, CancellationToken ct = default);
    Task<AlbumUpload> ConfirmAsync(string userId, AlbumUploadPreview preview, Guid requestId, CancellationToken ct = default);
    Task<List<AlbumUpload>> GetJobsAsync(string userId, CancellationToken ct = default);
    Task<AlbumUpload?> GetJobAsync(string userId, int jobId, CancellationToken ct = default);
    Task CancelAsync(string userId, int jobId, CancellationToken ct = default);
    Task<Dictionary<string, List<Album>>> GetCurrentAlbumsAsync(string userId, IEnumerable<CreativeTonieDto> tonies, CancellationToken ct = default);
}

public class AlbumUploadService(IDbContextFactory<ApplicationDbContext> factory, IAlbumService albums,
    ITonieService tonies, IFamilyService family) : IAlbumUploadService
{
    public async Task<AlbumUploadPreview> PreviewAsync(string userId, int albumId, string householdId, string tonieId,
        AlbumUploadMode mode, int? profileId = null, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(mode)) throw new WorkflowException("Choose append or replace.");
        await using var db = await factory.CreateDbContextAsync(ct);
        if (!await HasTonieAccessAsync(db, userId, householdId, tonieId, ct))
            throw new WorkflowException("Tonie not found in your household. Refresh your Tonies first.");
        if (profileId.HasValue) await family.ValidateSelectionAsync(userId, profileId.Value, albumId, householdId, tonieId, ct);
        var album = await albums.GetAlbumAsync(userId, albumId, ct);
        if (album.Tracks.Count == 0 || album.Tracks.Count > 99 ||
            album.Tracks.Any(t => t.MediaLibraryItem.UserId != userId))
            throw new WorkflowException("Choose an album with 1–99 tracks from your library.");
        var tonie = await tonies.GetCreativeTonieDetailsAsync(userId, householdId, tonieId, true, ct);
        ValidateCapacity(album, tonie, mode);
        var seconds = album.Tracks.Sum(t => t.MediaLibraryItem.DurationSeconds) + (mode == AlbumUploadMode.Append ? tonie.SecondsPresent : 0);
        var count = album.Tracks.Count + (mode == AlbumUploadMode.Append ? tonie.ChaptersPresent : 0);
        return new AlbumUploadPreview(album, tonie, mode, profileId, ContentFingerprint(tonie),
            seconds, count);
    }

    public async Task<AlbumUpload> ConfirmAsync(string userId, AlbumUploadPreview preview, Guid requestId, CancellationToken ct = default)
    {
        if (requestId == Guid.Empty) throw new WorkflowException("Reload the confirmation page.");
        await using var db = await factory.CreateDbContextAsync(ct);
        var existing = await db.AlbumUploads.SingleOrDefaultAsync(j => j.UserId == userId && j.RequestId == requestId, ct);
        if (existing != null) return existing;
        var fresh = await PreviewAsync(userId, preview.Album.Id, preview.Tonie.HouseholdId, preview.Tonie.Id, preview.Mode, preview.ProfileId, ct);
        if (fresh.Album.Revision != preview.Album.Revision || fresh.Fingerprint != preview.Fingerprint ||
            TrackFingerprint(fresh.Album) != TrackFingerprint(preview.Album))
            throw new WorkflowException("The album or Tonie changed. Review a fresh confirmation before uploading.");
        var tracks = fresh.Album.Tracks.OrderBy(t => t.Position)
            .Select(t => new AlbumUploadTrack(t.MediaLibraryItemId, t.MediaLibraryItem.FileUploadId,
                t.MediaLibraryItem.Title, t.MediaLibraryItem.DurationSeconds, Guid.NewGuid().ToString())).ToList();
        var job = new AlbumUpload
        {
            UserId = userId, AlbumId = fresh.Album.Id, AlbumTitle = fresh.Album.Title, AlbumRevision = fresh.Album.Revision,
            HouseholdId = fresh.Tonie.HouseholdId, TonieId = fresh.Tonie.Id, TonieName = fresh.Tonie.Name,
            FamilyProfileId = fresh.ProfileId, Mode = fresh.Mode, RequestId = requestId,
            BeforeChaptersJson = JsonSerializer.Serialize(fresh.Tonie.Chapters ?? []), TracksJson = JsonSerializer.Serialize(tracks)
        };
        db.AlbumUploads.Add(job);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            // A double click in another circuit may have committed the same request.
            await using var retry = await factory.CreateDbContextAsync(ct);
            return await retry.AlbumUploads.SingleOrDefaultAsync(j => j.UserId == userId && j.RequestId == requestId, ct)
                ?? throw new WorkflowException("Could not queue this upload. Refresh and try again.");
        }
        return job;
    }

    public static Task<bool> HasTonieAccessAsync(ApplicationDbContext db, string userId, string householdId, string tonieId, CancellationToken ct) =>
        db.Characters.AnyAsync(c => c.ExternalCharacterId == tonieId && c.Household!.ExternalId == householdId &&
            c.Type == Client.Models.Enums.CharacterType.Creative && c.Household.Members.Any(m => m.UserId == userId), ct);

    public static void ValidateCapacity(Album album, CreativeTonieDto tonie, AlbumUploadMode mode)
    {
        if (tonie.Transcoding) throw new WorkflowException("This Tonie is still processing audio. Try again when it finishes.");
        if (tonie.Chapters == null || tonie.Chapters.Count != tonie.ChaptersPresent)
            throw new WorkflowException("The cloud chapter list is incomplete. Refresh and try again.");
        if (album.Tracks.Any(t => !float.IsFinite(t.MediaLibraryItem.DurationSeconds) || t.MediaLibraryItem.DurationSeconds <= 0))
            throw new WorkflowException("Every track needs a known audio duration before uploading.");
        var seconds = album.Tracks.Sum(t => t.MediaLibraryItem.DurationSeconds);
        var availableSeconds = mode == AlbumUploadMode.Append ? tonie.SecondsRemaining : tonie.SecondsRemaining + tonie.SecondsPresent;
        var availableChapters = mode == AlbumUploadMode.Append ? tonie.ChaptersRemaining : tonie.ChaptersRemaining + tonie.ChaptersPresent;
        if (!float.IsFinite(availableSeconds) || seconds > availableSeconds || album.Tracks.Count > availableChapters)
            throw new WorkflowException("This album does not fit. Choose a shorter album or explicitly replace the current chapters.");
    }

    public static string ContentFingerprint(CreativeTonieDto tonie) => ChapterFingerprint(tonie.Chapters ?? []);
    public static string ChapterFingerprint(IEnumerable<ChapterDto> chapters) =>
        JsonSerializer.Serialize(chapters.Select(c => new { c.Id, c.Title, File = JsonSerializer.Serialize(c.File) }));
    public static string TrackFingerprint(Album album) => JsonSerializer.Serialize(album.Tracks.OrderBy(t => t.Position)
        .Select(t => new { t.MediaLibraryItemId, t.MediaLibraryItem.FileUploadId, t.MediaLibraryItem.Title, t.MediaLibraryItem.DurationSeconds }));

    public async Task<List<AlbumUpload>> GetJobsAsync(string userId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.AlbumUploads.AsNoTracking().Where(j => j.UserId == userId).OrderByDescending(j => j.Created).Take(100).ToListAsync(ct);
    }

    public async Task<AlbumUpload?> GetJobAsync(string userId, int jobId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.AlbumUploads.AsNoTracking().SingleOrDefaultAsync(j => j.Id == jobId && j.UserId == userId, ct);
    }

    public async Task CancelAsync(string userId, int jobId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var job = await db.AlbumUploads.SingleOrDefaultAsync(j => j.Id == jobId && j.UserId == userId, ct)
            ?? throw new WorkflowException("Upload not found.");
        if (job.Status is not (AlbumUploadStatus.Pending or AlbumUploadStatus.Staging))
            throw new WorkflowException("This upload has reached the cloud. It can no longer be cancelled.");
        job.CancelRequested = true;
        job.Revision = Guid.NewGuid();
        await db.SaveChangesAsync(ct);
    }

    public async Task<Dictionary<string, List<Album>>> GetCurrentAlbumsAsync(string userId, IEnumerable<CreativeTonieDto> tonies, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var successful = await db.AlbumUploads.AsNoTracking().Include(j => j.Album).ThenInclude(a => a.Tracks).ThenInclude(t => t.MediaLibraryItem)
            .Where(j => j.UserId == userId && j.Status == AlbumUploadStatus.Completed).OrderByDescending(j => j.Created).ToListAsync(ct);
        var result = new Dictionary<string, List<Album>>();
        foreach (var tonie in tonies)
        {
            // Confirmed chapter IDs, not titles or a queued job, establish an association.
            var ids = (tonie.Chapters ?? []).Select(c => c.Id).ToHashSet();
            result[$"{tonie.HouseholdId}/{tonie.Id}"] = successful
                .Where(j => j.HouseholdId == tonie.HouseholdId && j.TonieId == tonie.Id &&
                    j.Tracks.Count > 0 && j.Tracks.All(t => ids.Contains(t.ChapterId)) &&
                    j.Album.Revision == j.AlbumRevision &&
                    j.Tracks.Select(t => (t.LibraryItemId, t.FileId, t.Title, t.Seconds)).SequenceEqual(
                        j.Album.Tracks.OrderBy(t => t.Position).Select(t =>
                            (t.MediaLibraryItemId, t.MediaLibraryItem.FileUploadId, t.MediaLibraryItem.Title, t.MediaLibraryItem.DurationSeconds))))
                .Select(j => j.Album).DistinctBy(a => a.Id).ToList();
        }
        return result;
    }
}
