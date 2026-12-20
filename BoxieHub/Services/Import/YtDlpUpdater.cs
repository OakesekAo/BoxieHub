using Microsoft.Extensions.Options;

namespace BoxieHub.Services.Import;

public sealed class YtDlpUpdater(IYtDlpRunner runner, IOptions<YtDlpOptions> options,
    ILogger<YtDlpUpdater> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.AutoUpdate) return;
        // Yield startup; an update failure must never prevent the application from starting.
        await Task.Yield();
        using var timer = new PeriodicTimer(TimeSpan.FromHours(Math.Clamp(options.Value.UpdateIntervalHours, 1, 168)));
        do
        {
            try
            {
                await runner.RunAsync(["--ignore-config", "--no-plugin-dirs", "--update"],
                    TimeSpan.FromMinutes(2), null, stoppingToken);
                var version = await runner.RunAsync(["--ignore-config", "--version"],
                    TimeSpan.FromSeconds(15), null, stoppingToken);
                logger.LogInformation("yt-dlp update check succeeded; installed version {Version}", version.Trim());
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogWarning(ex, "yt-dlp update check failed; will retry on schedule"); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
