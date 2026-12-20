using BoxieHub.Models;
using BoxieHub.Services.Audio;

namespace BoxieHub.Services;

/// <summary>Stages one device upload once and verifies metadata before library persistence.</summary>
public sealed class AudioFileImportService(IMediaLibraryService library, IAudioAnalysisService analysis)
{
    public async Task<MediaLibraryItem> SaveAsync(string userId, Stream input, MediaLibraryItemDto metadata, CancellationToken ct = default)
    {
        var extension = Path.GetExtension(metadata.OriginalFileName ?? "").ToLowerInvariant();
        metadata.ContentType = extension switch
        {
            ".mp3" => "audio/mpeg", ".m4a" => "audio/mp4", ".wav" => "audio/wav",
            ".ogg" => "audio/ogg", ".flac" => "audio/flac",
            _ => throw new WorkflowException("Choose an MP3, M4A, WAV, OGG, or FLAC audio file.")
        };
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + extension);
        await using var staged = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        const long maxBytes = 200L * 1024 * 1024;
        var buffer = new byte[81920];
        int count;
        while ((count = await input.ReadAsync(buffer, ct)) > 0)
        {
            if (staged.Length + count > maxBytes) throw new WorkflowException("File is too large. Maximum size is 200 MB.");
            await staged.WriteAsync(buffer.AsMemory(0, count), ct);
        }
        if (staged.Length == 0) throw new WorkflowException("This audio file is empty. Choose another file.");
        staged.Position = 0;
        var verified = await analysis.GetActualDurationAsync(staged, metadata.ContentType, ct);
        var duration = verified ?? metadata.DurationSeconds;
        if (!float.IsFinite(duration) || duration <= 0)
            throw new WorkflowException("We couldn’t read this audio file’s duration. Try exporting it as MP3 or WAV and upload again.");
        metadata.DurationSeconds = duration;
        metadata.FileSizeBytes = staged.Length;
        staged.Position = 0;
        return await library.AddToLibraryAsync(userId, staged, metadata, ct: ct);
    }
}
