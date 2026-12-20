using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;

namespace BoxieHub.Services.Import;

public sealed class YtDlpOptions
{
    public string ExecutablePath { get; set; } = "yt-dlp";
    public bool EnableFallback { get; set; } = true;
    public bool AutoUpdate { get; set; } = true;
    public int UpdateIntervalHours { get; set; } = 24;
}

public sealed class YtDlpException(string message) : Exception(message);

public interface IYtDlpRunner
{
    Task<string> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout,
        IProgress<double>? progress, CancellationToken ct);
}

/// <summary>One gate protects the executable from updates during an active operation.</summary>
public sealed class YtDlpRunner(IOptions<YtDlpOptions> options) : IYtDlpRunner, IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);

    public async Task<string> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout,
        IProgress<double>? progress, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(timeout);
            var start = new ProcessStartInfo(options.Value.ExecutablePath)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                RedirectStandardInput = true, CreateNoWindow = true
            };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = new Process { StartInfo = start };
            try
            {
                if (!process.Start()) throw new YtDlpException("yt-dlp could not be started.");
            }
            catch (System.ComponentModel.Win32Exception)
            {
                throw new YtDlpException("yt-dlp is not installed or could not be started.");
            }
            process.StandardInput.Close();
            var stdout = ReadAsync(process.StandardOutput, true, progress, deadline.Token);
            // Drain stderr concurrently, but never expose signed URLs or raw diagnostics to the UI.
            var stderr = ReadAsync(process.StandardError, false, progress, deadline.Token);
            try
            {
                await Task.WhenAll(process.WaitForExitAsync(deadline.Token), stdout, stderr);
                if (process.ExitCode != 0)
                    throw new YtDlpException($"yt-dlp exited with code {process.ExitCode}.");
                return await stdout;
            }
            catch (Exception)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
                try { await Task.WhenAll(stdout, stderr); } catch { /* Original error wins. */ }
                ct.ThrowIfCancellationRequested();
                if (deadline.IsCancellationRequested)
                    throw new YtDlpException("yt-dlp exceeded its operation timeout.");
                throw;
            }
        }
        finally { gate.Release(); }
    }

    private static async Task<string> ReadAsync(StreamReader reader, bool capture,
        IProgress<double>? progress, CancellationToken ct)
    {
        var output = new StringBuilder();
        var line = new StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), ct)) != 0)
        {
            if (capture)
            {
                if (output.Length + count > 8 * 1024 * 1024)
                    throw new YtDlpException("yt-dlp returned too much metadata.");
                output.Append(buffer, 0, count);
            }
            foreach (var character in buffer.AsSpan(0, count))
            {
                if (character is '\n' or '\r')
                {
                    var text = line.ToString();
                    const string prefix = "boxie-progress:";
                    if (text.StartsWith(prefix, StringComparison.Ordinal)
                        && double.TryParse(text[prefix.Length..].Trim().TrimEnd('%'),
                            NumberStyles.Float, CultureInfo.InvariantCulture, out var percent)
                        && double.IsFinite(percent))
                        progress?.Report(Math.Clamp(percent / 100, 0, 1));
                    line.Clear();
                }
                else if (line.Length < 1024) line.Append(character);
            }
        }
        return output.ToString();
    }

    public void Dispose() => gate.Dispose();
}
