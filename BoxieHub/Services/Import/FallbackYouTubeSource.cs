using Microsoft.Extensions.Options;

namespace BoxieHub.Services.Import;

public sealed class FallbackYouTubeSource(IYouTubeSource primary, IYouTubeSource fallback,
    IOptions<YtDlpOptions> options, ILogger<FallbackYouTubeSource> logger) : IYouTubeSource
{
    public Task<YouTubeVideoInfo> GetVideoAsync(string url, CancellationToken ct)
        => ExecuteAsync(() => primary.GetVideoAsync(url, ct), () => fallback.GetVideoAsync(url, ct), ct);

    public Task<YouTubePlaylistInfo> GetPlaylistAsync(string id, CancellationToken ct)
        => ExecuteAsync(() => primary.GetPlaylistAsync(id, ct), () => fallback.GetPlaylistAsync(id, ct), ct);

    public Task<Stream> DownloadAsync(string url, IProgress<double>? progress, CancellationToken ct)
        => ExecuteAsync(() => primary.DownloadAsync(url, progress, ct), () => fallback.DownloadAsync(url, progress, ct), ct);

    private async Task<T> ExecuteAsync<T>(Func<Task<T>> first, Func<Task<T>> second, CancellationToken ct)
    {
        try { return await first(); }
        catch (YtDlpException ex)
        {
            ct.ThrowIfCancellationRequested();
            logger.LogWarning(ex, "Primary yt-dlp operation failed; fallback enabled: {Fallback}", options.Value.EnableFallback);
            if (!options.Value.EnableFallback)
                throw new InvalidOperationException("YouTube import is temporarily unavailable. Please try again later.");
            try { return await second(); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception fallbackError)
            {
                logger.LogWarning(fallbackError, "YoutubeExplode fallback also failed");
                throw new InvalidOperationException("YouTube import is temporarily unavailable. Please try again later.");
            }
        }
    }
}
