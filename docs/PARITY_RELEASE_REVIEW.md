# Albums, family listening and workflow release review

Date: 2026-12-20. Baseline: `bb51e1f` (short-token repair, PR #4).
Scope: `PARITY_IMPLEMENTATION.md` and the workflows in `CREATIVE_MANAGER_PARITY.md`.
The implementation is independent; no reference application code or artwork was copied.

## Delivered behavior

Home and navigation lead to albums, Tonies, family listening and Add audio.
The existing library, YouTube video/playlist imports, podcast subscriptions,
metadata, chapter management, linked accounts, storage, notifications and job
history remain accessible. Existing import screens share workflow navigation.
The home page now shows the owner's real album collection, library totals,
first-use guidance and listening shortcuts in Bootstrap phone-first grids.
A five-action phone dock keeps albums, adding audio, Tonies and family reachable.
The footer is compact and shows account-appropriate links.

The reported YouTube and RSS failures happened before storage: both returned
HTTP 403. The RSS media host accepts an honest BoxieHub User-Agent; the maintained
YoutubeExplode client was updated from 6.5.6 to 6.6.4. Read-only Tower checks of
the previously failed URLs downloaded 958,980 and 6,849,139 bytes respectively.
Imports now have explicit preview/load actions. The worker serializes progress
writes and coordinates cancellation with saving; bounded downloads dispose
partial streams and reject overlong audio before saving.

Device uploads read browser metadata from the local File without a server
round trip, then send audio once. Server-side analysis repairs unknown browser
duration before persistence. A temporary delete-on-close file bounds staging
memory; real byte counts and the 200 MB limit are checked during streaming.
Storage settings report the actual configured provider and library usage.
Tower already has PostgreSQL 17 with persistent host storage; local database
audio is tested. No extra PostgreSQL or MinIO container is required for this fix.

Albums have ordered reusable library tracks, nested folders, covers inherited
from ancestors, family visibility and optional shop prices. Folder import reads
up to 500 files/500 MB, orders audio by filename, imports cover pictures and honors
`.hidden` markers. A failed file is reported without hiding successful imports.

Album upload is album → Tonie → review → confirm → durable progress. Append is
explicit; replacement additionally requires acknowledgement. The worker stages
all files, rechecks ownership, assignments, album revision, capacity and cloud
contents, then applies one ordered chapter-list PATCH. Transcoding is polled.
An interrupted or uncertain PATCH is never automatically repeated. Single-track
uploads and chapter edits share the same per-Tonie mutation gate. Reorder now
refreshes cloud chapters under that gate and rejects stale membership.

Current-album cards require completed jobs, all confirmed chapter IDs and
unchanged album revision/track metadata. Pending and uncertain jobs are separate.
Editing an uploaded album invalidates its current-content association rather than
misrepresenting what is on the Tonie.

Family profiles have avatars and assigned Tonies. Selecting a profile rotates
the parent's persisted security stamp, signs a restricted listener cookie, and
revokes old connected parent circuits. A shared session guard redirects revoked
tabs; old parent cookies fail on their next request. Parent login is required to
return to administration. Audio/artwork endpoints check listener visibility,
unlocks, ownership and current household membership. Covers of locked albums
remain visible in the shop catalogue.

The optional shop is off by default. Parents grant earned credits and create
one-use vouchers; listeners unlock an album once and reuse it. Balance changes,
ledger rows, purchases and voucher redemption commit atomically with optimistic
concurrency checks. This is a family credit system, not money/payment processing.

## Independent review

The implement, ASP.NET Core, code-review and PR skills were used. Separate
standards and spec reviews identified and corrected stale reordering, concurrent
folder cycles, reused editor drafts, mutable current-album associations and
existing-parent-tab authorization. Focused regressions cover each finding.
A second security review accepted the stamp/circuit and current-album fixes;
real browser acceptance additionally caught the need to redirect static routes
after circuit revocation and input fields whose disabled buttons only updated
on blur. SessionGuard and immediate input binding address those issues.
Importer review additionally found and corrected cancellation during saving and
zero-duration device uploads. Browser account cleanup exposed a migrated-schema
owner-deletion failure that EnsureCreated-based tests had missed. The PostgreSQL
tests now run actual migrations. Four family reference constraints use
`NO ACTION DEFERRABLE INITIALLY DEFERRED`, allowing owner cascades to complete
while still rejecting direct deletion of referenced tracks at commit.
See [PostgreSQL's foreign-key semantics](https://www.postgresql.org/docs/17/ddl-constraints.html#DDL-CONSTRAINTS-FK).

## Automated evidence

Stable Linux .NET 10 Release: **329 passed, 0 failed, 0 skipped**.
The suite includes seven disposable PostgreSQL tests: double voucher redemption,
concurrent purchases, duplicate confirmation, ordered membership rows, parent
account deletion, direct referenced-track rejection, and concurrent folder moves. Every test database has a unique
`boxie_parity_test_` prefix and is deleted after use. No production DB is used for
these concurrency tests.

The prior skips and placeholder importer tests have been replaced by executable
regressions: generated real MP3 audio, a hosted worker with actual database
storage, cancellation propagation and a testable YouTube network boundary.
The legacy Explicit live-cloud fixture is excluded; bounded live acceptance uses
`tools/ParityCloudProbe` instead, without logging credentials or blanket mutation
tests.

Coverage is measured with the Microsoft Code Coverage collector and
`BoxieHub.Tests/coverage.runsettings`. New core service line coverage in the
pre-final-guard run: AlbumService 98.1%, AlbumUploadService 96.8%,
AlbumUploadProcessor 83.2%, FolderAlbumImportService 92.5%, FamilyService 97.3%.
The whole application measured 36.1% instrumented line coverage before the final migration fix; browser execution
is separate and not included in that figure. This release does **not** claim
100% code coverage. Coverage and TRX artifacts are retained on Tower.

Tests cover isolation, nesting/cycles, revisions, cover replacement/deletion,
ordering, capacity, changed confirmations, cancellation during staging, staging
restart, uncertain PATCH, transcoding errors/timeouts, removed assignments,
private history, current-album accuracy, cookie renewal, circuit revocation,
listener files and UI confirmation. HTTP contract tests exercise real client
serialization and mocked upstream responses without mocking the cloud client.

GitHub CI runs the regression suite with PostgreSQL, collects coverage, checks
migration/model consistency, builds a fresh schema, publishes, and runs the
synthetic-account desktop/mobile browser harness. The live upload probe is
opt-in and is never executed by CI.

## Migration and browser acceptance

Fresh PostgreSQL migration passed. Migration of a restored production copy passed
and preserved its one user; production was not restored or replaced for testing.
EF reports no pending model changes. An isolated migration downgrade to TowerNet10Hosting followed by reapplication
also passed. Desktop (1280 px) and phone (390 px) browser acceptance passed registration,
confirmation, all existing workflow routes, folder/WAV import, nested and hidden
albums, inherited covers, track order, byte-range audio preview, credits, vouchers,
purchases, listener cookies, old-cookie rejection, two-tab revocation, parent
reauthentication and responsive layouts. No JS errors or HTTP 5xx occurred. The
synthetic account was deleted. Screenshots and logs are retained locally.

## Deployment and bounded cloud acceptance

Pending final release gates. Only the single three-second append to the Creative
Tonie with the smallest used duration is authorized. Fresh inventory selected
Eli-Tonie (224 seconds, one chapter), ahead of 1,801 and 3,001 seconds on the other
two Tonies. All three were idle. The probe checks every existing chapter against
the persisted before-snapshot and refuses to repeat its dated acceptance marker.
Physical Toniebox playback requires the household's check after cloud completion.

## Operational limits

The worker, hierarchy gates, mutation gates and immediate circuit revocation
assume one application instance, matching Tower's deployment. A horizontally
scaled deployment would require distributed coordination. Email delivery and
password-recovery delivery remain unconfigured. Simultaneous aggregation across
multiple cloud credentials is not part of this parity scope; the selected
default account remains the ordinary sync source.
