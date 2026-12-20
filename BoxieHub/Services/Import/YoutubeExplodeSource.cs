using YoutubeExplode;
using YoutubeExplode.Common;
using YoutubeExplode.Videos.Streams;

namespace BoxieHub.Services.Import;

public sealed class YoutubeExplodeSource : IYouTubeSource, IDisposable
{
    private readonly YoutubeClient _client = new();

    public void Dispose() => _client.Dispose();

    public async Task<YouTubeVideoInfo> GetVideoAsync(string url, CancellationToken ct)
    {
        var video = await _client.Videos.GetAsync(url, ct);
        return new YouTubeVideoInfo
        {
            Id = video.Id, Title = video.Title, Description = video.Description,
            Author = video.Author.ChannelTitle, Duration = video.Duration ?? TimeSpan.Zero,
            ThumbnailUrl = video.Thumbnails.OrderByDescending(t => t.Resolution.Area).FirstOrDefault()?.Url ?? "",
            UploadDate = video.UploadDate
        };
    }

    public async Task<YouTubePlaylistInfo> GetPlaylistAsync(string id, CancellationToken ct)
    {
        var playlist = await _client.Playlists.GetAsync(id, ct);
        var result = new YouTubePlaylistInfo
        {
            Id = playlist.Id, Title = playlist.Title, Description = playlist.Description,
            Author = playlist.Author?.ChannelTitle ?? "Unknown",
            ThumbnailUrl = playlist.Thumbnails.OrderByDescending(t => t.Resolution.Area).FirstOrDefault()?.Url ?? ""
        };
        await foreach (var video in _client.Playlists.GetVideosAsync(id, ct))
        {
            result.Videos.Add(new YouTubeVideoInfo
            {
                Id = video.Id, Title = video.Title, Author = video.Author.ChannelTitle,
                Description = "", Duration = video.Duration ?? TimeSpan.Zero,
                ThumbnailUrl = video.Thumbnails.OrderByDescending(t => t.Resolution.Area).FirstOrDefault()?.Url ?? ""
            });
            if (result.Videos.Count == 50) break;
        }
        result.VideoCount = result.Videos.Count;
        return result;
    }

    public async Task<Stream> DownloadAsync(string url, IProgress<double>? progress, CancellationToken ct)
    {
        var manifest = await _client.Videos.Streams.GetManifestAsync(url, ct);
        // The import worker stores M4A: do not silently save WebM/video with an M4A extension.
        var audio = manifest.GetAudioOnlyStreams().Where(s => s.Container == Container.Mp4)
            .OrderBy(s => s.Bitrate).FirstOrDefault()
            ?? throw new InvalidOperationException("No compatible M4A audio stream is available for this video.");
        const long maxBytes = 200L * 1024 * 1024;
        if (audio.Size.Bytes > maxBytes)
            throw new InvalidOperationException("Audio exceeds the 200 MB import limit.");
        var output = new MemoryStream();
        try
        {
            using var input = await _client.Videos.Streams.GetAsync(audio, ct);
            var buffer = new byte[81920];
            int count;
            while ((count = await input.ReadAsync(buffer, ct)) > 0)
            {
                if (output.Length + count > maxBytes)
                    throw new InvalidOperationException("Audio exceeds the 200 MB import limit.");
                await output.WriteAsync(buffer.AsMemory(0, count), ct);
                if (audio.Size.Bytes > 0) progress?.Report(Math.Min(1, (double)output.Length / audio.Size.Bytes));
            }
            output.Position = 0;
            progress?.Report(1);
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }
}
