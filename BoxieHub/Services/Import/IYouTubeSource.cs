namespace BoxieHub.Services.Import;

/// <summary>Network boundary: yt-dlp first, with an optional YoutubeExplode fallback.</summary>
public interface IYouTubeSource
{
    Task<YouTubeVideoInfo> GetVideoAsync(string url, CancellationToken ct);
    Task<YouTubePlaylistInfo> GetPlaylistAsync(string id, CancellationToken ct);
    Task<Stream> DownloadAsync(string url, IProgress<double>? progress, CancellationToken ct);
}
