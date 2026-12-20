# YouTube downloader operations

BoxieHub uses the official yt-dlp executable for video previews, playlist previews
and M4A downloads. YoutubeExplode is only attempted if yt-dlp fails to start,
times out, fails its process operation or returns unusable JSON. Successful
yt-dlp operations never call YoutubeExplode. User cancellations and application
validation failures do not start a fallback.

The container installs yt-dlp, Node.js 24 from the official Node image, and FFmpeg.
It does not rely on the distribution's potentially older Node package.
The yt-dlp release download is
checked against the upstream SHA256 manifest during image build. yt-dlp runs as
the application user, without a shell, inherited configuration files or plugins.
User links become canonical YouTube URLs passed as individual process arguments.
Imports retain the 90 minute, 200 MB and 50 playlist-entry limits. Partial downloads
are monitored for size and removed on cancellation, failure or completion.

## Updates

The background updater checks the official yt-dlp release channel on startup and
every 24 hours. It uses yt-dlp's own `--update` command, not a custom extractor or
custom update server. A shared process gate makes updates wait for an active
operation to finish. Update failures are logged and do not stop BoxieHub startup.
The next scheduled check retries. Installed version and successful update checks
appear in the application logs.

The executable directory `/opt/yt-dlp` is writable by the non-root application
user. Updates persist across container restarts. Recreating the container starts
with the version bundled in its image and checks for updates again. Rebuilds
download the current release; use the Docker build argument `YTDLP_RELEASE` to
bundle a specific upstream tag when diagnosing a release regression.

YoutubeExplode is a compiled .NET dependency and cannot safely replace itself
inside a running application. Weekly Dependabot checks create dependency PRs;
the regression/browser workflow verifies changes before normal release.
Docker base images (including Node.js) are also checked weekly. Node.js and FFmpeg
receive updates when the image is rebuilt; they are not mutated by the downloader updater.

Configuration under `YouTubeDownloader` (or matching environment variables):

| Setting | Default | Purpose |
| --- | --- | --- |
| `ExecutablePath` | `yt-dlp` | Installed executable, resolved through PATH |
| `EnableFallback` | `true` | Permit YoutubeExplode after a primary process failure |
| `AutoUpdate` | `true` | Check for yt-dlp updates at startup and on schedule |
| `UpdateIntervalHours` | `24` | Check interval, bounded to 1–168 hours |

For local development install the official yt-dlp executable and Node.js on PATH.
Use a writable executable directory if enabling self-update. A missing executable
is logged and can use the fallback, rather than preventing application startup.

## Acceptance

`dotnet run --project tools/YouTubeProbe -- <YouTube URL>` downloads and verifies
audio duration through the primary provider only. It does not save library files,
change failed jobs or contact Tonie Cloud. `--update` instead checks the actual
updater and prints the installed version. Run both inside the built image as its
normal application user to verify packaging and permissions.

The public downloader interface and CLI integration are maintained using the
[official yt-dlp documentation](https://github.com/yt-dlp/yt-dlp#readme).
