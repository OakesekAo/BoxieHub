using BoxieHub.Models;
using BoxieHub.Services.Audio;

namespace BoxieHub.Services.Albums;

public record FolderImportFile(string Path, long Size, Func<CancellationToken, Task<Stream>> Open);
public record FolderImportResult(int RootAlbumId, int Albums, int Tracks, List<string> Warnings);

public interface IFolderAlbumImportService
{
    Task<FolderImportResult> ImportAsync(string userId, IReadOnlyList<FolderImportFile> files,
        Func<string, Task>? progress = null, CancellationToken ct = default);
}

public class FolderAlbumImportService(IAlbumService albums, IMediaLibraryService library, IAudioAnalysisService audio) : IFolderAlbumImportService
{
    private static readonly Dictionary<string, string> AudioTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp3"] = "audio/mpeg", [".m4a"] = "audio/mp4", [".ogg"] = "audio/ogg",
        [".wav"] = "audio/wav", [".flac"] = "audio/flac", [".aac"] = "audio/aac"
    };

    public static string ValidatePath(string path)
    {
        var parts = path.Replace('\\', '/').Split('/');
        if (parts.Length is < 2 or > 13 || path.Length > 1024 ||
            parts.Any(p => string.IsNullOrWhiteSpace(p) || p is "." or ".." || p.Length > 200 || p.Any(c => char.IsControl(c) || c is ':' or '\0')))
            throw new WorkflowException("The folder contains an invalid or deeply nested filename.");
        return string.Join('/', parts);
    }

    public async Task<FolderImportResult> ImportAsync(string userId, IReadOnlyList<FolderImportFile> files,
        Func<string, Task>? progress = null, CancellationToken ct = default)
    {
        if (files.Count is < 1 or > 500 || files.Any(f => f.Size < 0 || f.Size > 200L * 1024 * 1024) ||
            files.Sum(f => f.Size) > 500L * 1024 * 1024)
            throw new WorkflowException("Choose up to 500 files, under 500 MB in total and 200 MB per file.");
        var normalized = files.Select(f => f with { Path = ValidatePath(f.Path) }).ToList();
        if (normalized.Select(f => f.Path.Split('/')[0]).Distinct().Count() != 1 ||
            normalized.Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalized.Count)
            throw new WorkflowException("Choose one folder with unique filenames.");
        var folders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in normalized)
        {
            var segments = file.Path.Split('/');
            for (var length = 1; length < segments.Length; length++) folders.Add(string.Join('/', segments.Take(length)));
        }
        if (folders.Count > 100) throw new WorkflowException("Choose a folder with no more than 100 album folders.");
        foreach (var folder in folders)
        {
            if (normalized.Count(f => DirectoryOf(f.Path) == folder && AudioTypes.ContainsKey(System.IO.Path.GetExtension(f.Path))) > 99)
                throw new WorkflowException("Each album folder can contain up to 99 audio tracks.");
        }
        var created = new Dictionary<string, Album>(StringComparer.Ordinal);
        var warnings = new List<string>();
        var trackCount = 0;
        foreach (var folder in folders.OrderBy(f => f.Count(c => c == '/')).ThenBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            if (folder.Split('/').Contains(".@__thumb")) continue;
            var ownFiles = normalized.Where(f => DirectoryOf(f.Path) == folder).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
            var parentPath = folder.Contains('/') ? folder[..folder.LastIndexOf('/')] : null;
            var parentId = parentPath != null && created.TryGetValue(parentPath, out var parent) ? parent.Id : (int?)null;
            var hidden = ownFiles.Any(f => System.IO.Path.GetFileName(f.Path).Equals(".hidden", StringComparison.OrdinalIgnoreCase));
            var album = await albums.SaveAlbumAsync(userId, null, folder.Split('/')[^1], null, parentId, hidden, 0, [], ct: ct);
            created[folder] = album;
            var cover = ownFiles.Where(f => IsCover(f.Path)).OrderBy(f => CoverPriority(f.Path)).ThenBy(f => f.Path).FirstOrDefault();
            if (cover != null)
            {
                try
                {
                    if (cover.Size > 5 * 1024 * 1024) throw new WorkflowException("Cover is larger than 5 MB.");
                    await using var stream = await cover.Open(ct);
                    using var buffer = new MemoryStream();
                    await stream.CopyToAsync(buffer, ct);
                    await albums.SetCoverAsync(userId, album.Id, buffer.ToArray(), ct);
                    album = await albums.GetAlbumAsync(userId, album.Id, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { warnings.Add($"Could not use the cover in {folder}."); }
            }
            var ids = new List<int>();
            foreach (var file in ownFiles.Where(f => AudioTypes.ContainsKey(System.IO.Path.GetExtension(f.Path))))
            {
                if (progress != null) await progress($"Importing {file.Path}");
                try
                {
                    await using var source = await file.Open(ct);
                    using var buffer = new MemoryStream();
                    await source.CopyToAsync(buffer, ct);
                    buffer.Position = 0;
                    var contentType = AudioTypes[System.IO.Path.GetExtension(file.Path)];
                    var duration = await audio.GetActualDurationAsync(buffer, contentType, ct);
                    if (!duration.HasValue || !float.IsFinite(duration.Value) || duration.Value <= 0)
                        throw new WorkflowException("Could not read audio duration.");
                    buffer.Position = 0;
                    var item = await library.AddToLibraryAsync(userId, buffer, new MediaLibraryItemDto
                    {
                        Title = System.IO.Path.GetFileNameWithoutExtension(file.Path), OriginalFileName = System.IO.Path.GetFileName(file.Path),
                        DurationSeconds = duration.Value, ContentType = contentType, FileSizeBytes = buffer.Length,
                        Description = $"Imported from {folder}", Tags = ["folder-import"]
                    }, ct: ct);
                    ids.Add(item.Id);
                    trackCount++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { warnings.Add($"Could not import {file.Path}. Its audio could not be read or stored."); }
            }
            await albums.SaveAlbumAsync(userId, album.Id, album.Title, album.Description, album.ParentId, hidden, 0, ids, album.Revision, ct);
        }
        if (created.Count == 0) throw new WorkflowException("No album folders were found.");
        return new FolderImportResult(created.First().Value.Id, created.Count, trackCount, warnings);
    }

    private static string DirectoryOf(string path) => path[..path.LastIndexOf('/')];
    private static bool IsCover(string path) => new[] { ".png", ".jpg", ".jpeg", ".webp", ".gif" }.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant());
    private static int CoverPriority(string path) => System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant() switch
    { "cover" => 0, "front" => 1, "folder" => 2, _ => 3 };
}
