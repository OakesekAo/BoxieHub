using BoxieHub.Data;
using BoxieHub.Models;
using Microsoft.EntityFrameworkCore;

namespace BoxieHub.Services.Albums;

public interface IAlbumService
{
    Task<List<Album>> GetAlbumsAsync(string userId, bool familyVisible = false, CancellationToken ct = default);
    Task<Album> GetAlbumAsync(string userId, int id, CancellationToken ct = default);
    Task<Album> SaveAlbumAsync(string userId, int? id, string title, string? description, int? parentId,
        bool hidden, int creditPrice, IReadOnlyList<int> trackIds, Guid? expectedRevision = null, CancellationToken ct = default);
    Task SetCoverAsync(string userId, int id, byte[]? bytes, CancellationToken ct = default);
    Task DeleteAlbumAsync(string userId, int id, CancellationToken ct = default);
    Task<string?> GetCoverUrlAsync(string userId, int id, CancellationToken ct = default);
}

public class AlbumService(IDbContextFactory<ApplicationDbContext> factory) : IAlbumService
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> HierarchyGates = new();
    public async Task<List<Album>> GetAlbumsAsync(string userId, bool familyVisible = false, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var albums = await db.Albums.AsNoTracking().Include(a => a.Tracks).ThenInclude(t => t.MediaLibraryItem)
            .Where(a => a.UserId == userId).OrderBy(a => a.Title).ToListAsync(ct);
        if (!familyVisible) return albums;
        var hidden = albums.Where(a => a.Hidden).Select(a => a.Id).ToHashSet();
        bool changed;
        do
        {
            changed = false;
            foreach (var album in albums.Where(a => a.ParentId.HasValue && hidden.Contains(a.ParentId.Value)))
                changed |= hidden.Add(album.Id);
        } while (changed);
        return albums.Where(a => !hidden.Contains(a.Id)).ToList();
    }

    public async Task<Album> GetAlbumAsync(string userId, int id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Albums.AsNoTracking().Include(a => a.Tracks).ThenInclude(t => t.MediaLibraryItem)
            .FirstOrDefaultAsync(a => a.Id == id && a.UserId == userId, ct)
            ?? throw new WorkflowException("Album not found.");
    }

    public async Task<Album> SaveAlbumAsync(string userId, int? id, string title, string? description, int? parentId,
        bool hidden, int creditPrice, IReadOnlyList<int> trackIds, Guid? expectedRevision = null, CancellationToken ct = default)
    {
        // The durable worker and web app run on one host. Serialize all ancestry
        // reads and writes per owner, including moves of different album rows.
        var gate = HierarchyGates.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            return await SaveCoreAsync(userId, id, title, description, parentId, hidden, creditPrice, trackIds, expectedRevision, ct);
        }
        finally { gate.Release(); }
    }

    private async Task<Album> SaveCoreAsync(string userId, int? id, string title, string? description, int? parentId,
        bool hidden, int creditPrice, IReadOnlyList<int> trackIds, Guid? expectedRevision, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(title) || title.Trim().Length > 200 ||
            description?.Length > 1000 || creditPrice is < 0 or > 100000 || trackIds.Count > 99 || trackIds.Distinct().Count() != trackIds.Count)
            throw new WorkflowException("Enter an album title, a valid price, and up to 99 different tracks.");
        await using var db = await factory.CreateDbContextAsync(ct);
        var album = id.HasValue
            ? await db.Albums.Include(a => a.Tracks).FirstOrDefaultAsync(a => a.Id == id && a.UserId == userId, ct)
                ?? throw new WorkflowException("Album not found.")
            : new Album { UserId = userId };
        if (id.HasValue && expectedRevision != album.Revision)
            throw new WorkflowException("This album changed. Reload it before saving.");
        var visited = new HashSet<int>();
        var ancestorId = parentId;
        while (ancestorId.HasValue)
        {
            if (ancestorId == id || !visited.Add(ancestorId.Value))
                throw new WorkflowException("An album cannot be inside itself.");
            var ancestor = await db.Albums.SingleOrDefaultAsync(a => a.Id == ancestorId && a.UserId == userId, ct)
                ?? throw new WorkflowException("Parent album not found.");
            ancestorId = ancestor.ParentId;
        }
        if (await db.MediaLibraryItems.CountAsync(m => m.UserId == userId && trackIds.Contains(m.Id), ct) != trackIds.Count)
            throw new WorkflowException("One or more tracks are no longer in your library.");
        album.Title = title.Trim();
        album.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        album.ParentId = parentId;
        album.Hidden = hidden;
        album.CreditPrice = creditPrice;
        album.Revision = Guid.NewGuid();
        // Retain existing rows so changing track order cannot violate the unique membership index.
        db.AlbumTracks.RemoveRange(album.Tracks.Where(t => !trackIds.Contains(t.MediaLibraryItemId)));
        for (var position = 0; position < trackIds.Count; position++)
        {
            var track = album.Tracks.FirstOrDefault(t => t.MediaLibraryItemId == trackIds[position]);
            if (track == null) album.Tracks.Add(new AlbumTrack { MediaLibraryItemId = trackIds[position], Position = position });
            else track.Position = position;
        }
        if (!id.HasValue) db.Albums.Add(album);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new WorkflowException("This album changed. Reload it before saving."); }
        return album;
    }

    public async Task SetCoverAsync(string userId, int id, byte[]? bytes, CancellationToken ct = default)
    {
        if (bytes is not null && (bytes.Length > 5 * 1024 * 1024 || ImageType(bytes) == null))
            throw new WorkflowException("Choose a PNG, JPEG, GIF or WebP cover smaller than 5 MB.");
        await using var db = await factory.CreateDbContextAsync(ct);
        var album = await db.Albums.SingleOrDefaultAsync(a => a.Id == id && a.UserId == userId, ct)
            ?? throw new WorkflowException("Album not found.");
        var oldCover = album.CoverId;
        album.Cover = bytes == null ? null : new FileUpload
        {
            Id = Guid.NewGuid(), Data = bytes, ContentType = ImageType(bytes),
            FileCategory = "AlbumCover", FileName = "album-cover", FileSizeBytes = bytes.Length
        };
        album.CoverId = album.Cover?.Id;
        if (album.Cover != null) db.FileUploads.Add(album.Cover);
        album.Revision = Guid.NewGuid();
        if (oldCover.HasValue)
        {
            var old = await db.FileUploads.FindAsync([oldCover.Value], ct);
            if (old != null) db.FileUploads.Remove(old);
        }
        await db.SaveChangesAsync(ct);
    }

    private static string? ImageType(byte[] data)
    {
        if (data.Length >= 8 && data.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return "image/png";
        if (data.Length >= 3 && data[0] == 255 && data[1] == 216 && data[2] == 255) return "image/jpeg";
        if (data.Length >= 6 && System.Text.Encoding.ASCII.GetString(data, 0, 6) is "GIF87a" or "GIF89a") return "image/gif";
        if (data.Length >= 12 && System.Text.Encoding.ASCII.GetString(data, 0, 4) == "RIFF" &&
            System.Text.Encoding.ASCII.GetString(data, 8, 4) == "WEBP") return "image/webp";
        return null;
    }

    public async Task<string?> GetCoverUrlAsync(string userId, int id, CancellationToken ct = default)
    {
        var albums = await GetAlbumsAsync(userId, ct: ct);
        var visited = new HashSet<int>();
        Album? current = albums.Find(a => a.Id == id);
        while (current != null && visited.Add(current.Id))
        {
            if (current.CoverId.HasValue) return $"/uploads/{current.CoverId}";
            current = albums.Find(a => a.Id == current.ParentId);
        }
        return null;
    }

    public async Task DeleteAlbumAsync(string userId, int id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var album = await db.Albums.SingleOrDefaultAsync(a => a.Id == id && a.UserId == userId, ct)
            ?? throw new WorkflowException("Album not found.");
        if (await db.Albums.AnyAsync(a => a.ParentId == id, ct) || await db.AlbumUploads.AnyAsync(j => j.AlbumId == id, ct))
            throw new WorkflowException("Move nested albums first. Albums with upload history must be kept; you can hide them.");
        db.Albums.Remove(album);
        if (album.CoverId.HasValue)
        {
            var cover = await db.FileUploads.FindAsync([album.CoverId.Value], ct);
            if (cover != null) db.FileUploads.Remove(cover);
        }
        await db.SaveChangesAsync(ct);
    }
}
