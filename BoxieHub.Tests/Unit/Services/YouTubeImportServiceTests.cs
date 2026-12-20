using BoxieHub.Services.Import;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BoxieHub.Tests.Unit.Services;

[Trait("Category", "Unit")]
public class YouTubeImportServiceTests
{
    private const string VideoUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";
    private const string PlaylistUrl = "https://www.youtube.com/playlist?list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf";
    private readonly Mock<IYouTubeSource> _source = new(MockBehavior.Strict);
    private YouTubeImportService Service => new(_source.Object, NullLogger<YouTubeImportService>.Instance);

    [Theory]
    [InlineData(1, true)]
    [InlineData(5400, true)]
    [InlineData(5401, false)]
    [InlineData(0, false)]
    public async Task MetadataValidatesActualDuration(int seconds, bool valid)
    {
        _source.Setup(s => s.GetVideoAsync(VideoUrl, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new YouTubeVideoInfo { Title = "A story", Duration = TimeSpan.FromSeconds(seconds) });
        var result = await Service.GetVideoInfoAsync(VideoUrl);
        result.IsValid.Should().Be(valid);
        if (!valid) result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("not_a_url")]
    [InlineData("")]
    [InlineData("https://example.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://youtube.com.evil.example/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/watch?v=invalid_video_id_12345")]
    public async Task InvalidVideoDoesNotReachNetwork(string url)
    {
        (await Service.GetVideoInfoAsync(url)).IsValid.Should().BeFalse();
        _source.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MetadataFailureProducesUsefulPublicMessage()
    {
        _source.Setup(s => s.GetVideoAsync(VideoUrl, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("403 https://private.example/?secret=hidden"));
        var result = await Service.GetVideoInfoAsync(VideoUrl);
        result.IsValid.Should().BeFalse();
        result.ErrorMessage.Should().NotContain("secret").And.Contain("upload");
    }

    [Fact]
    public async Task DownloadForwardsStreamProgressAndCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var progressValues = new List<double>();
        var progress = new InlineProgress(progressValues.Add);
        var bytes = new byte[] { 1, 2, 3 };
        _source.Setup(s => s.DownloadAsync(VideoUrl, progress, cancellation.Token))
            .Returns(() => { progress.Report(.5); progress.Report(1); return Task.FromResult<Stream>(new MemoryStream(bytes)); });
        using var result = await Service.DownloadAudioAsync(VideoUrl, progress, cancellation.Token);
        using var saved = new MemoryStream();
        await result.CopyToAsync(saved);
        saved.ToArray().Should().Equal(bytes);
        progressValues.Should().Equal(.5, 1);
    }

    [Fact]
    public async Task PlaylistLimitsCountAndValidatesEachVideo()
    {
        _source.Setup(s => s.GetPlaylistAsync("PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new YouTubePlaylistInfo { Videos = Enumerable.Range(0, 60)
                .Select(i => new YouTubeVideoInfo { Duration = TimeSpan.FromSeconds(i == 0 ? 5401 : 30) }).ToList() });
        var result = await Service.GetPlaylistInfoAsync(PlaylistUrl);
        result.IsValid.Should().BeTrue();
        result.VideoCount.Should().Be(50);
        result.Videos[0].IsValid.Should().BeFalse();
        result.Videos.Skip(1).Should().OnlyContain(v => v.IsValid);
    }

    [Theory]
    [InlineData(PlaylistUrl, true)]
    [InlineData(VideoUrl, false)]
    [InlineData("https://example.com/playlist?list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf", false)]
    public async Task PlaylistDetectionChecksHost(string url, bool expected)
        => (await Service.IsPlaylistUrlAsync(url)).Should().Be(expected);

    [Fact]
    public async Task CancellationIsPreservedAcrossAllOperations()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service.GetVideoInfoAsync(VideoUrl, cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service.GetPlaylistInfoAsync(PlaylistUrl, cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service.DownloadAudioAsync(VideoUrl, ct: cancellation.Token));
        _source.VerifyNoOtherCalls();
    }

    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
