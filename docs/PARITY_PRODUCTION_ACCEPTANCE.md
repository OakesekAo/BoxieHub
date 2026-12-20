# Parity production acceptance — 2026-12-20

PR #6 deployed revision `f1643ae082c10983e4b84ef7e7b1e02f5a991983`.
Home, mobile navigation, albums, family listening and optional credits/vouchers
are live. YouTube, RSS and device upload repairs are live.

The stable Linux release suite passed 329 cases without failures or skips,
including seven real PostgreSQL cases. GitHub Actions passed regression,
migration/model checks, publish and Chromium desktop/mobile workflows.
Isolated Tower browser acceptance also executed real YouTube and RSS forms,
MP3/WAV saves, a 20 MB phone upload, server duration fallback, folder albums,
family restrictions and restart/content-hash persistence checks.
This does not claim 100% code coverage.

Production registration, confirmation, login, required-field validation and
unlinked household isolation passed without HTTP/JavaScript errors.
The synthetic account was deleted. The deployed assembly matched the tested
publish. Protected database/configuration/key backups passed checksums and an
isolated database restore. Staging routes, containers and databases were removed.
Other Tower services were preserved.

Tower uses persistent Docker PostgreSQL storage. No MinIO setup was required.
The first deployment rolled back automatically after a configuration ownership
failure. The corrected non-root image passed an isolated startup check before
the successful deployment. The repository Dockerfile also assigns published
files to the runtime user so protected configuration remains readable on future
standard builds.

## Bounded live cloud check

Fresh inventory selected Eli-Tonie, with 224 seconds and one chapter.
Album job 1 appended exactly one quiet three-second test chapter and completed
cloud processing without reported errors. The original chapter's title,
duration and position remain; the test chapter follows it.
Physical Toniebox playback remains unverified.

Tonie Cloud regenerated existing chapter IDs and file references. The original
probe's immutable-ID assertion was therefore invalid. A follow-up reconciles
known successful PATCH request/response positions into local album and usage
identities. It never infers identities during ordinary sync or replays an
uncertain mutation. Existing confirmation snapshots remain unchanged.
The test chapter must not be uploaded again.

Protected release backup:
`/var/lib/tower-services/boxie-release-parity-f1643ae-retry`.
