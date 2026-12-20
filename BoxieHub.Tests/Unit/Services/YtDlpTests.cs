using System.Diagnostics;
using BoxieHub.Services.Import;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace BoxieHub.Tests.Unit.Services;

public class YtDlpTests
{
    private const string Url = "https://youtu.be/R7OxutH5AZY?si=Ava3_p4F626aAxXD";
    private const string CanonicalUrl = "https://www.youtube.com/watch?v=R7OxutH5AZY";
    private const string Metadata = """
        {"id":"R7OxutH5AZY","title":"Flamingo","description":"Dance",
         "channel":"Danny Go!","duration":240.5,"thumbnail":"https://example.com/cover.jpg",
         "upload_date":"20261201"}
        """;

    [Fact]
    public async Task SharedLinkMetadataUsesCanonicalUrlAndSeparateArguments()
    {
        var runner = new FakeRunner { Output = Metadata };
        var video = await new YtDlpSource(runner).GetVideoAsync(Url, default);
        video.Title.Should().Be("Flamingo");
        video.Author.Should().Be("Danny Go!");
        video.Duration.TotalSeconds.Should().Be(240.5);
        video.UploadDate.Should().Be(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        runner.Calls.Single().Should().ContainInOrder("--", CanonicalUrl);
        runner.Calls.Single().Should().Contain("--ignore-config").And.Contain("--no-plugin-dirs");
        runner.Calls.Single().Should().NotContain(Url);
    }

    [Theory]
    [InlineData("--exec evil")]
    [InlineData("file:///tmp/file")]
    [InlineData("https://youtube.com.evil.example/watch?v=R7OxutH5AZY")]
    public async Task InvalidLinksNeverLaunchAProcess(string url)
    {
        var runner = new FakeRunner();
        await Assert.ThrowsAsync<ArgumentException>(() => new YtDlpSource(runner).GetVideoAsync(url, default));
        runner.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task PlaylistHandlesMissingMetadataAndLimitsEntries()
    {
        var entries = string.Join(",", Enumerable.Repeat("""{"id":"R7OxutH5AZY","title":"Track","duration":null}""", 60));
        var runner = new FakeRunner { Output = $$"""{"id":"PL1234567890","title":"Album","entries":[{{entries}}]}""" };
        var result = await new YtDlpSource(runner).GetPlaylistAsync("PL1234567890", default);
        result.Videos.Should().HaveCount(50);
        result.Videos.Should().OnlyContain(v => v.Duration == TimeSpan.Zero);
        runner.Calls.Single().Should().ContainInOrder("--playlist-end", "50");
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("not json")]
    public async Task MalformedMetadataProducesAFallbackEligibleFailure(string json)
    {
        var source = new YtDlpSource(new FakeRunner { Output = json });
        await Assert.ThrowsAsync<YtDlpException>(() => source.GetVideoAsync(Url, default));
    }

    [Fact]
    public async Task DownloadProducesM4aProgressAndRemovesScratchFiles()
    {
        string? directory = null;
        var runner = new FakeRunner { Output = Metadata, OnDownload = (args, progress, ct) =>
        {
            var path = args[Array.IndexOf(args, "--output") + 1].Replace("%(ext)s", "m4a");
            directory = Path.GetDirectoryName(path);
            File.WriteAllBytes(path, [1, 2, 3]);
            progress?.Report(.5);
            return Task.CompletedTask;
        } };
        var values = new List<double>();
        using var audio = await new YtDlpSource(runner).DownloadAsync(Url, new InlineProgress(values.Add), default);
        audio.Length.Should().Be(3);
        audio.Position.Should().Be(0);
        values.Should().ContainInOrder(.5, 1);
        Directory.Exists(directory).Should().BeFalse();
        runner.Calls.Last().Should().ContainInOrder("--format", "bestaudio[ext=m4a]");
    }

    [Fact]
    public async Task CancellationReapsDownloadBeforeDeletingItsFiles()
    {
        using var stop = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = false;
        string? directory = null;
        var runner = new FakeRunner { Output = Metadata, OnDownload = async (args, progress, ct) =>
        {
            directory = Path.GetDirectoryName(args[Array.IndexOf(args, "--output") + 1]);
            started.SetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            finally { exited = true; }
        } };
        var download = new YtDlpSource(runner).DownloadAsync(Url, null, stop.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        exited.Should().BeTrue();
        Directory.Exists(directory).Should().BeFalse();
    }

    [Fact]
    public async Task SizeLimitStopsAStillRunningDownloadAndCleansUp()
    {
        var stopped = false;
        string? directory = null;
        var runner = new FakeRunner { Output = Metadata, OnDownload = async (args, progress, ct) =>
        {
            var template = args[Array.IndexOf(args, "--output") + 1];
            directory = Path.GetDirectoryName(template);
            using (var file = File.Create(template + ".part")) file.SetLength(201L * 1024 * 1024);
            try { await Task.Delay(Timeout.Infinite, ct); }
            finally { stopped = true; }
        } };
        var task = new YtDlpSource(runner).DownloadAsync(Url, null, default);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => task.WaitAsync(TimeSpan.FromSeconds(5)));
        error.Message.Should().Contain("200 MB");
        stopped.Should().BeTrue();
        Directory.Exists(directory).Should().BeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5401)]
    public async Task InvalidDurationDoesNotDownload(int seconds)
    {
        var runner = new FakeRunner { Output = $$"""{"duration":{{seconds}}}""" };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new YtDlpSource(runner).DownloadAsync(Url, null, default));
        runner.Calls.Should().HaveCount(1);
    }

    [Fact]
    public async Task SuccessfulPrimaryNeverCallsFallback()
    {
        var first = new Mock<IYouTubeSource>(MockBehavior.Strict);
        var second = new Mock<IYouTubeSource>(MockBehavior.Strict);
        first.Setup(s => s.GetVideoAsync(Url, default)).ReturnsAsync(new YouTubeVideoInfo { Title = "Primary" });
        var result = await Fallback(first, second).GetVideoAsync(Url, default);
        result.Title.Should().Be("Primary");
        second.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PrimaryProcessFailureUsesFallbackForAllOperations()
    {
        var first = new Mock<IYouTubeSource>(MockBehavior.Strict);
        var second = new Mock<IYouTubeSource>(MockBehavior.Strict);
        first.Setup(s => s.GetVideoAsync(Url, default)).ThrowsAsync(new YtDlpException("failed"));
        first.Setup(s => s.GetPlaylistAsync("list", default)).ThrowsAsync(new YtDlpException("failed"));
        first.Setup(s => s.DownloadAsync(Url, null, default)).ThrowsAsync(new YtDlpException("failed"));
        second.Setup(s => s.GetVideoAsync(Url, default)).ReturnsAsync(new YouTubeVideoInfo { Title = "Fallback" });
        second.Setup(s => s.GetPlaylistAsync("list", default)).ReturnsAsync(new YouTubePlaylistInfo { Title = "Fallback" });
        second.Setup(s => s.DownloadAsync(Url, null, default)).ReturnsAsync(new MemoryStream([1]));
        var source = Fallback(first, second);
        (await source.GetVideoAsync(Url, default)).Title.Should().Be("Fallback");
        (await source.GetPlaylistAsync("list", default)).Title.Should().Be("Fallback");
        using var stream = await source.DownloadAsync(Url, null, default);
        stream.Length.Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationAndValidationNeverUseFallback(bool cancellation)
    {
        var first = new Mock<IYouTubeSource>(MockBehavior.Strict);
        var second = new Mock<IYouTubeSource>(MockBehavior.Strict);
        first.Setup(s => s.DownloadAsync(Url, null, default))
            .ThrowsAsync(cancellation ? new OperationCanceledException() : new InvalidOperationException("200 MB limit"));
        await Assert.ThrowsAnyAsync<Exception>(() => Fallback(first, second).DownloadAsync(Url, null, default));
        second.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedOrDisabledFallbackDoesNotExposeDiagnostics(bool enabled)
    {
        var first = new Mock<IYouTubeSource>(MockBehavior.Strict);
        var second = new Mock<IYouTubeSource>(MockBehavior.Strict);
        first.Setup(s => s.DownloadAsync(Url, null, default)).ThrowsAsync(new YtDlpException("private primary data"));
        if (enabled) second.Setup(s => s.DownloadAsync(Url, null, default))
            .ThrowsAsync(new Exception("Failed to extract the cipher manifest. private secondary data"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Fallback(first, second, enabled).DownloadAsync(Url, null, default));
        error.Message.Should().Contain("temporarily unavailable").And.NotContain("private").And.NotContain("cipher");
        error.InnerException.Should().BeNull();
        if (!enabled) second.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RealProcessDrainsBothPipesAndParsesProgress()
    {
        using var runner = RealRunner();
        var values = new List<double>();
        var script = OperatingSystem.IsWindows()
            ? """[Console]::Out.WriteLine('boxie-progress: 50.0%'); 1..4000 | ForEach-Object { [Console]::Error.WriteLine('diagnostic') }; [Console]::Out.WriteLine('done')"""
            : """printf 'boxie-progress: 50.0%%\n'; i=0; while [ $i -lt 4000 ]; do echo diagnostic >&2; i=$((i+1)); done; echo done""";
        var output = await runner.RunAsync(Script(script), TimeSpan.FromSeconds(15), new InlineProgress(values.Add), default);
        output.Should().Contain("done").And.NotContain("diagnostic");
        values.Should().Contain(.5);
    }

    [Fact]
    public async Task RealProcessTimeoutTerminatesAndReleasesGate()
    {
        using var runner = RealRunner();
        var script = OperatingSystem.IsWindows() ? "Start-Sleep -Seconds 30" : "sleep 30";
        await Assert.ThrowsAsync<YtDlpException>(() => runner.RunAsync(Script(script), TimeSpan.FromMilliseconds(300), null, default));
        var output = await runner.RunAsync(Script("echo recovered"), TimeSpan.FromSeconds(10), null, default);
        output.Should().Contain("recovered");
    }

    [Fact]
    public async Task RunnerDoesNotStartAnotherOperationDuringAnImport()
    {
        using var directory = new ScratchDirectory();
        var entered = Path.Combine(directory.Path, "entered");
        var release = Path.Combine(directory.Path, "release");
        var secondEntered = Path.Combine(directory.Path, "second");
        using var runner = RealRunner();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        // Generated temporary paths contain no quotes; scripts here are fixed test fixtures.
        var firstScript = OperatingSystem.IsWindows()
            ? $"[IO.File]::WriteAllText('{entered}', '1'); while (!(Test-Path '{release}')) {{ Start-Sleep -Milliseconds 20 }}"
            : $"touch '{entered}'; while [ ! -f '{release}' ]; do sleep 0.02; done";
        var secondScript = OperatingSystem.IsWindows()
            ? $"[IO.File]::WriteAllText('{secondEntered}', '1')"
            : $"touch '{secondEntered}'";
        var first = runner.RunAsync(Script(firstScript), TimeSpan.FromSeconds(10), null, timeout.Token);
        while (!File.Exists(entered)) await Task.Delay(20, timeout.Token);
        var second = runner.RunAsync(Script(secondScript), TimeSpan.FromSeconds(10), null, timeout.Token);
        try
        {
            await Task.Delay(100, timeout.Token);
            File.Exists(secondEntered).Should().BeFalse();
        }
        finally { await File.WriteAllTextAsync(release, "1", timeout.Token); }
        await Task.WhenAll(first, second);
        File.Exists(secondEntered).Should().BeTrue();
    }

    [Fact]
    public async Task UpdateFailureDoesNotFailApplicationStartup()
    {
        var runner = new Mock<IYtDlpRunner>(MockBehavior.Strict);
        var attempted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.Setup(r => r.RunAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<TimeSpan>(), null, It.IsAny<CancellationToken>()))
            .Returns(() => { attempted.SetResult(); throw new YtDlpException("Unavailable"); });
        using var updater = new YtDlpUpdater(runner.Object, Options.Create(new YtDlpOptions()), NullLogger<YtDlpUpdater>.Instance);
        await updater.StartAsync(default);
        await attempted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        updater.ExecuteTask!.IsFaulted.Should().BeFalse();
        await updater.StopAsync(default);
    }

    [Fact]
    public async Task UpdaterChecksAtStartupAndUsesInstalledVersion()
    {
        var runner = new Mock<IYtDlpRunner>(MockBehavior.Strict);
        runner.Setup(r => r.RunAsync(It.Is<IReadOnlyList<string>>(a => a.Contains("--update")),
            It.IsAny<TimeSpan>(), null, It.IsAny<CancellationToken>())).ReturnsAsync("updated");
        var checkedVersion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.Setup(r => r.RunAsync(It.Is<IReadOnlyList<string>>(a => a.Contains("--version")),
            It.IsAny<TimeSpan>(), null, It.IsAny<CancellationToken>()))
            .Returns(() => { checkedVersion.SetResult(); return Task.FromResult("2026.12.01"); });
        using var updater = new YtDlpUpdater(runner.Object, Options.Create(new YtDlpOptions()), NullLogger<YtDlpUpdater>.Instance);
        await updater.StartAsync(default);
        await checkedVersion.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await updater.StopAsync(default);
        runner.VerifyAll();
    }

    [Fact]
    public async Task DisabledUpdaterDoesNotLaunchAnything()
    {
        var runner = new Mock<IYtDlpRunner>(MockBehavior.Strict);
        using var updater = new YtDlpUpdater(runner.Object, Options.Create(new YtDlpOptions { AutoUpdate = false }),
            NullLogger<YtDlpUpdater>.Instance);
        await updater.StartAsync(default);
        await updater.StopAsync(default);
        runner.VerifyNoOtherCalls();
    }

    private static FallbackYouTubeSource Fallback(Mock<IYouTubeSource> first, Mock<IYouTubeSource> second, bool enabled = true)
        => new(first.Object, second.Object, Options.Create(new YtDlpOptions { EnableFallback = enabled }),
            NullLogger<FallbackYouTubeSource>.Instance);

    private static YtDlpRunner RealRunner() => new(Options.Create(new YtDlpOptions
        { ExecutablePath = OperatingSystem.IsWindows() ? "powershell.exe" : "/bin/sh" }));

    private static string[] Script(string script) => OperatingSystem.IsWindows()
        ? ["-NoProfile", "-NonInteractive", "-Command", script] : ["-c", script];

    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    private sealed class ScratchDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("boxie-runner-test-").FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }

    private sealed class FakeRunner : IYtDlpRunner
    {
        public string Output { get; init; } = "{}";
        public List<string[]> Calls { get; } = [];
        public Func<string[], IProgress<double>?, CancellationToken, Task>? OnDownload { get; init; }
        public async Task<string> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, IProgress<double>? progress, CancellationToken ct)
        {
            Calls.Add(arguments.ToArray());
            if (arguments.Contains("--output") && OnDownload != null)
                await OnDownload(arguments.ToArray(), progress, ct);
            return Output;
        }
    }
}
