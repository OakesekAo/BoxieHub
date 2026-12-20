using BoxieHub.Models;
using BoxieHub.Services;
using BoxieHub.Services.Audio;
using Moq;
using Xunit;

namespace BoxieHub.Tests.Unit.Services;

public class AudioFileImportServiceTests
{
    private readonly Mock<IMediaLibraryService> library = new(MockBehavior.Strict);
    private readonly Mock<IAudioAnalysisService> analysis = new();
    private AudioFileImportService Service => new(library.Object, analysis.Object);
    private static MediaLibraryItemDto Metadata(string name = "recording.wav") => new() { Title = "Recording", OriginalFileName = name };

    [Fact]
    public async Task UnsupportedExtensionDoesNotReadOrPersist()
    {
        using var input = new MemoryStream([1]);
        await Assert.ThrowsAsync<WorkflowException>(() => Service.SaveAsync("owner", input, Metadata("image.png")));
        Assert.Equal(0, input.Position);
        library.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EmptyFileDoesNotPersist()
    {
        using var input = new MemoryStream();
        await Assert.ThrowsAsync<WorkflowException>(() => Service.SaveAsync("owner", input, Metadata()));
        library.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public async Task UnknownOrInvalidDurationCannotCreateUnusableTrack(float browserDuration)
    {
        using var input = new MemoryStream([1, 2]);
        var dto = Metadata(); dto.DurationSeconds = browserDuration;
        await Assert.ThrowsAsync<WorkflowException>(() => Service.SaveAsync("owner", input, dto));
        library.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ActualDurationAndSizeOverrideBrowserClaims()
    {
        using var input = new MemoryStream([1, 2, 3]);
        var dto = Metadata("recording.MP3"); dto.DurationSeconds = 999; dto.FileSizeBytes = 999;
        analysis.Setup(a => a.GetActualDurationAsync(It.IsAny<Stream>(), "audio/mpeg", It.IsAny<CancellationToken>())).ReturnsAsync(5f);
        library.Setup(l => l.AddToLibraryAsync("owner", It.IsAny<Stream>(), dto, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaLibraryItem { Title = "Recording" });
        await Service.SaveAsync("owner", input, dto);
        Assert.Equal(5f, dto.DurationSeconds); Assert.Equal(3, dto.FileSizeBytes);
        Assert.Equal("audio/mpeg", dto.ContentType);
        Assert.True(input.CanRead);
    }

    [Fact]
    public async Task OversizedUntrustedStreamFailsBeforeAnalysisOrPersistence()
    {
        using var input = new ZeroStream(200L * 1024 * 1024 + 1);
        await Assert.ThrowsAsync<WorkflowException>(() => Service.SaveAsync("owner", input, Metadata()));
        analysis.VerifyNoOtherCalls(); library.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CancellationDoesNotPersist()
    {
        using var input = new MemoryStream([1, 2]);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service.SaveAsync("owner", input, Metadata(), cancellation.Token));
        library.VerifyNoOtherCalls();
    }

    private sealed class ZeroStream(long remaining) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = (int)Math.Min(remaining, buffer.Length);
            buffer.Span[..count].Clear(); remaining -= count;
            return ValueTask.FromResult(count);
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
