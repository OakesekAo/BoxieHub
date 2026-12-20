using BoxieHub.Services.Audio;
using BoxieHub.Services.Import;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

// Read-only source acceptance: no database, library saves or Tonie mutations.
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(12));
using var runner = new YtDlpRunner(Options.Create(new YtDlpOptions
{
    ExecutablePath = Environment.GetEnvironmentVariable("YTDLP_PATH") ?? "yt-dlp"
}));
if (args is ["--update"])
{
    await runner.RunAsync(["--ignore-config", "--no-plugin-dirs", "--update"], TimeSpan.FromMinutes(2), null, timeout.Token);
    Console.WriteLine("UPDATE_CHECK_PASS");
}
else if (args.Length == 1)
{
    var source = new YtDlpSource(runner);
    var video = await source.GetVideoAsync(args[0], timeout.Token);
    using var audio = await source.DownloadAsync(args[0], null, timeout.Token);
    var analysis = new AudioAnalysisService(NullLogger<AudioAnalysisService>.Instance);
    var seconds = await analysis.GetActualDurationAsync(audio, "audio/mp4", timeout.Token);
    if (seconds is null or <= 0 || Math.Abs(seconds.Value - video.Duration.TotalSeconds) > 3)
        throw new InvalidOperationException("Downloaded audio duration does not match metadata.");
    Console.WriteLine($"YTDLP_DOWNLOAD_PASS bytes={audio.Length} seconds={seconds} provider=yt-dlp");
}
else throw new ArgumentException("Supply one YouTube URL, or --update.");
Console.WriteLine("YTDLP_VERSION " + (await runner.RunAsync(["--version"], TimeSpan.FromSeconds(15), null, timeout.Token)).Trim());
