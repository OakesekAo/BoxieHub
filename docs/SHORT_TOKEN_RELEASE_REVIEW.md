# Short-token loading repair review

## Problem and correction

Account linking validated credentials without using the token cache. Subsequent
household loading subtracted five minutes from `expires_in`, causing
`ArgumentOutOfRangeException` for a 300-second token. A fixed five-minute reuse
condition also made shorter tokens unusable.

Cache records now contain the token and one reuse deadline. The safety margin
is 10% of lifetime, capped at five minutes. The deadline starts before the HTTP
request, never extends upstream validity, and is checked even when a cache
entry remains present. A token that expires during the request is rejected.
Malformed/missing/non-positive expiration and empty/missing access tokens are
rejected. Fresh credential validation still bypasses cached tokens.

The Tonies page displays friendly retry instructions and a support reference.
Server diagnostics record the reference, exception type and stack without
rendering raw exception messages to the browser. OAuth failures log status,
not response bodies.

## Additional confirmed finding

Cache reads did not filter households by user. Two-user tests reproduced
foreign Tonies appearing in a list and foreign local-image operations succeeding.
Lists, cached details, image changes and local refresh updates now require
household membership. Cloud discovery creates membership from the authenticated
response. Unlinking removes only the caller's membership when another member
still uses the household.

This is a correction of the earlier review's incomplete ownership assessment.
It does not establish a complete authorization audit of every legacy controller.
Cloud mutations still use the caller's default linked cloud credentials.

## Checks and review decision

- Before: mocked 300-second token reproduced the reported zero-duration
  `AbsoluteExpirationRelativeToNow` exception.
- After: deterministic token lifetime, request-delay, invalid-response,
  invalidation and fresh-password-validation checks pass.
- bUnit checks safe error rendering and successful retry while retaining the
  linked-account summary.
- Two-user tests cover private cached lists/details and image removal.
  Shared-household unlinking retains the other member's data.
- Local suite: **248 passed, 7 skipped, zero failures**, excluding
  `BoxieCloudIntegrationTests`, whose tests can mutate live cloud data.
- Linux release suite and publication are checked separately on Tower.
- Bounded production-account service probe: upstream lifetime **300 seconds**;
  **3 Tonies / 12 chapters**, followed by a successful cached read.
  The probe performs cloud reads and normal local cache synchronization only.
- No model or migration changes. Existing PostgreSQL records and application
  Data Protection keys are retained.

Review decision: approve this bounded loading/error/ownership repair. Existing
nullable/analyzer warnings remain. Album workflows, child profiles and optional
credits/vouchers are documented in [the parity comparison](CREATIVE_MANAGER_PARITY.md),
not claimed as delivered here.

## Deployment and rollback

Build using the stable Linux .NET 10 SDK/runtime. Retain the preceding runtime
image and a protected database/config/key snapshot under the existing backup
lock. Check queued/active jobs before stopping the app. Deploy only BoxieHub;
check health, framework assets, HTTPS and synthetic browser account workflows.

Membership creation is additive. Rolling back the image alone restores the
old cache-visibility bug; full data rollback requires the matching protected
dump and must account for subsequent user writes. No database restore is
performed merely to verify this release.

Physical Tonie playback, a real upload and email delivery remain outside the
successful read-only account check.
