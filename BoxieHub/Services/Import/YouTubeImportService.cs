using YoutubeExplode.Playlists;
using YoutubeExplode.Videos;

namespace BoxieHub.Services.Import;

/// <summary>Application rules for imports; all network I/O is behind IYouTubeSource.</summary>
public sealed class YouTubeImportService(IYouTubeSource source, ILogger<YouTubeImportService> logger) : IYouTubeImportService
{
    public async Task<YouTubeVideoInfo> GetVideoInfoAsync(string url, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsYouTubeUrl(url) || VideoId.TryParse(url) is null)
            return new() { IsValid = false, ErrorMessage = "Invalid YouTube URL. Please check the link and try again." };
        try
        {
            var video = await source.GetVideoAsync(url, ct);
            ValidateDuration(video);
            return video;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "YouTube metadata request failed");
            return new() { IsValid = false, ErrorMessage = FriendlyError(ex) };
        }
    }

    public async Task<Stream> DownloadAudioAsync(string url, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsYouTubeUrl(url) || VideoId.TryParse(url) is null)
            throw new ArgumentException("Invalid YouTube URL.", nameof(url));
        return await source.DownloadAsync(url, progress, ct);
    }

    public Task<bool> IsPlaylistUrlAsync(string url) => Task.FromResult(
        IsYouTubeUrl(url) && !string.IsNullOrEmpty(System.Web.HttpUtility.ParseQueryString(new Uri(url).Query)["list"]));

    public async Task<YouTubePlaylistInfo> GetPlaylistInfoAsync(string playlistUrl, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var id = IsYouTubeUrl(playlistUrl)
            ? System.Web.HttpUtility.ParseQueryString(new Uri(playlistUrl).Query)["list"] : null;
        if (string.IsNullOrEmpty(id) || PlaylistId.TryParse(id) is null)
            return new() { IsValid = false, ErrorMessage = "Invalid playlist URL. Please check the link and try again." };
        try
        {
            var playlist = await source.GetPlaylistAsync(id, ct);
            playlist.Videos = playlist.Videos.Take(50).ToList();
            foreach (var video in playlist.Videos) ValidateDuration(video);
            playlist.VideoCount = playlist.Videos.Count;
            return playlist;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "YouTube playlist request failed");
            return new() { IsValid = false, ErrorMessage = FriendlyError(ex) };
        }
    }

    private static bool IsYouTubeUrl(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme is "https" or "http"
        && (uri.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase));

    private static void ValidateDuration(YouTubeVideoInfo video)
    {
        video.IsValid = video.Duration > TimeSpan.Zero && video.Duration <= TimeSpan.FromMinutes(90);
        video.ErrorMessage = video.IsValid ? null : video.Duration <= TimeSpan.Zero
            ? "This video has no playable duration. Live streams and unavailable videos cannot be imported."
            : "Video is too long. Maximum allowed is 90 minutes.";
    }

    private static string FriendlyError(Exception ex)
    {
        if (ex is HttpRequestException)
            return "YouTube could not be reached. Try again, or upload the audio file from your device.";
        var message = ex.Message.ToLowerInvariant();
        if (message.Contains("private")) return "This video or playlist is private and cannot be imported.";
        if (message.Contains("unavailable") || message.Contains("not available")) return "This video or playlist is unavailable or has been removed.";
        if (message.Contains("age") || message.Contains("restricted")) return "This video is restricted and cannot be imported.";
        if (message.Contains("country") || message.Contains("region")) return "This video is not available in your region.";
        return "YouTube could not be reached. Try again, or upload the audio file from your device.";
    }
}
