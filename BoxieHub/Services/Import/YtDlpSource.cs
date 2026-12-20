using System.Globalization;
using System.Text.Json;
using YoutubeExplode.Playlists;
using YoutubeExplode.Videos;

namespace BoxieHub.Services.Import;

/// <summary>Uses the official yt-dlp executable without a shell or user-supplied options.</summary>
public sealed class YtDlpSource(IYtDlpRunner runner) : IYouTubeSource
{
    private const long MaxBytes = 200L * 1024 * 1024;
    private static readonly string[] Common =
    [
        "--ignore-config", "--no-plugin-dirs", "--no-cache-dir", "--no-update",
        "--js-runtimes", "node", "--socket-timeout", "30", "--retries", "2"
    ];

    public async Task<YouTubeVideoInfo> GetVideoAsync(string url, CancellationToken ct)
    {
        var canonical = VideoUrl(url);
        var json = await runner.RunAsync([.. Common, "--no-playlist", "--dump-single-json",
            "--skip-download", "--", canonical], TimeSpan.FromMinutes(2), null, ct);
        using var document = Parse(json);
        return Video(document.RootElement);
    }

    public async Task<YouTubePlaylistInfo> GetPlaylistAsync(string id, CancellationToken ct)
    {
        if (PlaylistId.TryParse(id) is not { } parsed)
            throw new ArgumentException("Invalid YouTube playlist.", nameof(id));
        var json = await runner.RunAsync([.. Common, "--flat-playlist", "--playlist-end", "50",
            "--dump-single-json", "--skip-download", "--",
            $"https://www.youtube.com/playlist?list={parsed}"], TimeSpan.FromMinutes(3), null, ct);
        using var document = Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
            throw new YtDlpException("yt-dlp returned no playlist entries.");
        var videos = entries.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object)
            .Take(50).Select(Video).ToList();
        return new YouTubePlaylistInfo
        {
            Id = Text(root, "id"), Title = Text(root, "title"), Description = Text(root, "description"),
            Author = Author(root), ThumbnailUrl = Thumbnail(root), Videos = videos, VideoCount = videos.Count
        };
    }

    public async Task<Stream> DownloadAsync(string url, IProgress<double>? progress, CancellationToken ct)
    {
        var canonical = VideoUrl(url);
        // Check duration before downloading even when called outside the normal preview flow.
        var video = await GetVideoAsync(canonical, ct);
        if (video.Duration <= TimeSpan.Zero || video.Duration > TimeSpan.FromMinutes(90))
            throw new InvalidOperationException("This video must have a playable duration of at most 90 minutes.");
        var directory = Directory.CreateTempSubdirectory("boxie-ytdlp-");
        try
        {
            await DownloadWithLimitAsync([.. Common, "--no-playlist", "--format", "bestaudio[ext=m4a]",
                "--max-filesize", "200M", "--match-filters", "!is_live & duration > 0 & duration <= 5400",
                "--fragment-retries", "2", "--newline", "--progress",
                "--progress-template", "download:boxie-progress:%(progress._percent_str)s",
                "--output", Path.Combine(directory.FullName, "audio.%(ext)s"), "--", canonical],
                directory, progress, ct);
            var path = Path.Combine(directory.FullName, "audio.m4a");
            if (!File.Exists(path))
                throw new InvalidOperationException("No audio was downloaded. The video must be playable and within the 90 minute / 200 MB limits.");
            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous);
            if (input.Length == 0 || input.Length > MaxBytes)
                throw new InvalidOperationException("Audio must contain data and be no larger than 200 MB.");
            var output = new MemoryStream((int)input.Length);
            try
            {
                await input.CopyToAsync(output, ct);
                output.Position = 0;
                progress?.Report(1);
                return output;
            }
            catch { output.Dispose(); throw; }
        }
        finally { directory.Delete(recursive: true); }
    }

    private async Task DownloadWithLimitAsync(string[] arguments, DirectoryInfo directory,
        IProgress<double>? progress, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var run = runner.RunAsync(arguments, TimeSpan.FromMinutes(10), progress, stop.Token);
        try
        {
            while (!run.IsCompleted)
            {
                if (directory.EnumerateFiles("*", SearchOption.AllDirectories).Sum(FileLength) > MaxBytes)
                    throw new InvalidOperationException("Audio exceeds the 200 MB import limit.");
                await Task.WhenAny(run, Task.Delay(200, ct));
                ct.ThrowIfCancellationRequested();
            }
            await run;
        }
        finally
        {
            // Reap the process before deleting its temporary files, including on cancellation/size limits.
            await stop.CancelAsync();
            try { await run; } catch { /* Caller observes the original error. */ }
        }
    }

    private static long FileLength(FileInfo file)
    {
        try { return file.Length; }
        catch (FileNotFoundException) { return 0; } // yt-dlp can rename a fragment while size is checked.
    }

    private static string VideoUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("https" or "http")
            || !(uri.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase))
            || VideoId.TryParse(url) is not { } id)
            throw new ArgumentException("Invalid YouTube URL.", nameof(url));
        return $"https://www.youtube.com/watch?v={id}";
    }

    private static JsonDocument Parse(string json)
    {
        try
        {
            var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object) return document;
            document.Dispose();
        }
        catch (JsonException) { }
        throw new YtDlpException("yt-dlp returned invalid metadata.");
    }

    private static YouTubeVideoInfo Video(JsonElement root)
    {
        var seconds = root.TryGetProperty("duration", out var duration) && duration.ValueKind == JsonValueKind.Number
            && duration.TryGetDouble(out var value) && double.IsFinite(value) && value > 0 && value < 86400
            ? value : 0;
        if (Text(root, "live_status") is "is_live" or "is_upcoming") seconds = 0;
        var date = DateTimeOffset.TryParseExact(Text(root, "upload_date"), "yyyyMMdd",
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var uploaded) ? uploaded : default;
        return new YouTubeVideoInfo
        {
            Id = Text(root, "id"), Title = Text(root, "title"), Description = Text(root, "description"),
            Author = Author(root), ThumbnailUrl = Thumbnail(root), Duration = TimeSpan.FromSeconds(seconds),
            UploadDate = date
        };
    }

    private static string Author(JsonElement root)
        => Text(root, "channel") is { Length: > 0 } channel ? channel : Text(root, "uploader");

    private static string Thumbnail(JsonElement root)
    {
        var thumbnail = Text(root, "thumbnail");
        if (thumbnail.Length > 0) return thumbnail;
        return root.TryGetProperty("thumbnails", out var thumbnails) && thumbnails.ValueKind == JsonValueKind.Array
            ? thumbnails.EnumerateArray().Select(t => Text(t, "url")).LastOrDefault() ?? "" : "";
    }

    private static string Text(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";
}
