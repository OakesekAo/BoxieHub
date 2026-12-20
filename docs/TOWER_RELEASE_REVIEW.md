# PR Review

## Summary

Integrate the eight later metadata-branch commits with .NET 10/Linux hosting.
Restore the family landing page, podcasts, upload jobs/history and feedback.
Review base: `ba1faf1`; reviewed implementation through `3abb984`.

## Overall Decision

Approve with comments. Concrete blockers were fixed and regression-tested.
Physical Tonie linking/upload acceptance remains open.

## Main Concerns

### Standards

The independent standards review found anonymous/cross-user upload progress,
startup deadlock above channel capacity, deletion of shared external files,
required S3 injection on database-only hosts and missing timer disposal.
Corrections add owner-filtered queries, concurrent recovery, shared-reference
checks, optional S3 capability and proper disposal.

### Spec

The independent requirements review found toast UI in an unused layout,
undiscoverable upload history, cached-token reuse in credential validation,
and recovery that could repeat cloud uploads. Corrections use the active
layout, add navigation, validate new credentials explicitly and distinguish
completed from uncertain uploads during recovery.

Historical USER_STORIES, NAVIGATION_FIX and RENDERMODE_FIX documents are absent
from the merged tree. Review used README, RESTRUCTURE_COMPLETE,
DURATION_TOAST_CRITICAL_FIXES and the household request.

## Blocking Issues

No unresolved blocker found in reviewed changes. Both reviewers confirmed the
original corrections. Their subsequent duplicate-upload finding was fixed:
Refreshing completes locally; interrupted Uploading requires checking before
retrying.

## Important Issues

Actual Tonie authentication, household sync, upload and physical playback need
the household account and one bounded test upload. Mocks do not establish them.

Registration still uses on-page confirmation with no configured email sender.
Verified email ownership and password-reset delivery must not be assumed.

## Suggestions

Replace historical completion claims with reproducible acceptance evidence.
Some inherited nullable/analyzer warnings and formatting remain.

## Tests

- Before repair, deployed Blazor runtime returned 404; browser interactivity
  passed after `MapStaticAssets`.
- Regression tests reproduced the 51-job deadlock and shared-file deletion
  before their corrections.
- Full integrated suite: 225 passed, 7 skipped, zero failures.
- New coverage: fresh password rejection despite cached token, owner-only
  progress, recovery beyond queue capacity, shared-file retention and no replay
  of completed/uncertain uploads.
- Fixed existing test fixtures that reused disposed contexts or asserted
  asynchronous Progress callbacks synchronously.
- EF reports no pending model changes.
- Migration SQL passed against an empty PostgreSQL database and an isolated
  restored copy of Tower's database; account count was preserved.
- Real HTTPS staging passed registration/confirmation/login, modern landing
  page, toast-container presence, new authenticated routes and Tonie-form
  validation with no HTTP or JavaScript errors. Synthetic account removed.
- .NET tests called EndToEnd are bUnit/mocks; separate Playwright tests provide
  the actual browser evidence. Real upstream API tests are not run implicitly.

## Security/Data Risk

Upload progress is authenticated and owner-filtered. Media access retains
ownership checks. Shared blobs survive another subscriber's deletion.
Application keys remain persistent and part of protected backups.
Household credentials are not committed.

## Regression Risk

Schema additions and new workers affect BoxieHub. Deployment requires a fresh
database dump and retained former image. Full database rollback needs the
matching backup; an image change alone is insufficient.

## Architecture / Coupling

Active layout owns notifications. Fresh credential validation is separate
from ordinary token caching. Recovery consumes concurrently with bounded
producers and respects cancellation.

## Final Notes

Real device success and email recovery remain separate acceptance work.
Other household applications are outside this BoxieHub release.
