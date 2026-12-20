# CreativeManager workflow comparison

Inspected 2026-12-19. Reference: [mwinkler/TonieBox.CreativeManager](https://github.com/mwinkler/TonieBox.CreativeManager)
at commit `67e454a7a2f8ad7e53cbc6d5fe008af25923e4e5`.
Evidence includes its README, `assets/overview.jpg`, UI pages and service/client
implementations. The reference app was not run against a cloud account.

No top-level LICENSE, COPYING or NOTICE file, or licensing statement in the
README, was found in this checkout. Bundled third-party assets do not establish
a license for the application. This comparison uses independently observed
workflows; no reference source code or artwork is incorporated into BoxieHub.

## Status definitions

**Verified** means a BoxieHub implementation and relevant automated checks were
inspected; it does not imply physical playback. **Partial** means the broad
capability exists but the workflow differs or acceptance is incomplete.
**Missing** means no implemented equivalent was found. **Unknown** marks a
runtime property that source inspection cannot establish.

Reference paths below are relative to `src/`; BoxieHub paths are relative to
`BoxieHub/`.

| Workflow | Reference evidence | BoxieHub evidence | Status and consequence |
| --- | --- | --- | --- |
| Browse Creative Tonies and their content | `TonieCreativeManager.Ui/Pages/Tonies.razor`; `TonieCreativeManager.Service/CreativeTonieService.cs` | `Components/Pages/Tonies/Index.razor`, `Details.razor`; `Services/TonieService.cs` | Verified. Live read-only sync loaded 3 Tonies and 12 chapters after the token fix. |
| Authenticate with short-lived OAuth tokens | `TonieCloud/TonieCloudClient.cs` | `Services/BoxieCloud/BoxieAuthService.cs`; `BoxieAuthServiceTests` | Verified in BoxieHub: 300-second upstream token, safe reuse, deadline refresh and invalid-response coverage. Reference runtime compatibility is unknown. |
| Picture-first media navigation with covers | `TonieCreativeManager.Ui/Pages/Upload.razor`, `Shared/Grid.razor`, `Shared/Item.razor`; overview screenshot | `Components/Pages/Library/Index.razor`, `Components/LibraryItemCard.razor` | Implemented: album cover cards, nested browsing, parent cover inheritance, shared navigation and a dedicated add-audio hub. |
| Local folder albums, inherited folder covers and hidden-folder markers | `TonieCreativeManager.Service/MediaService.cs` | Library file uploads, categories and tags | Implemented: first-class ordered albums and bounded folder import, including nested folders and .hidden markers. |
| Pick album, pick Tonie, review pictures, then upload | `Pages/Upload_SelectTonie.razor`, `Upload_Confirm.razor`, `Upload_Start.razor`, `Upload_Run.razor` in the reference UI | `Components/Pages/Library/Details.razor`; `Components/Pages/Tonies/Upload.razor` | Implemented: album → Tonie → visual review → durable progress, with explicit append or acknowledged replacement. |
| Upload an ordered album as multiple chapters in one operation | Reference `CreativeTonieService.Upload` sorts folder files; `TonieCloudClient.UploadFilesToCreateiveTonie` patches the new chapter list | `Services/Tonie/TonieUploadJobProcessor.cs` handles an individual library item/file | Implemented: stage every audio file, then apply one ordered chapter-list PATCH. No automatic replay after an uncertain cloud mutation. |
| Show which album is currently on a Tonie | Reference `PersistentData.TonieMapping`, `Pages/Tonies.razor`, `Shared/Item.razor` | `MediaLibraryUsage`, library usage history and Tonie chapter details | Implemented: associations require completed jobs, confirmed chapter IDs, and unchanged album revision and track metadata. |
| Wait for cloud transcoding | Reference `CreativeTonieService.Upload` polls until transcoding completes | `Services/Tonie/TonieUploadJobProcessor.cs`; progress/history pages | Implemented: cloud transcoding polling and errors/timeouts, durable history and safe restart recovery. Physical playback remains a separate acceptance check. |
| Choose a child profile and restrict its Tonies | Reference `Pages/User_Select.razor`, `User_Selected.razor`, `UserService.GetCreativeTonies`; `SessionService` | `Services/Family`; family pages; listener cookie and server policies | Implemented: avatars, assignments, restricted listener sessions and parent reauthentication, including revocation of existing parent circuits. |
| Earn/redeem vouchers and spend credits on albums/uploads | Reference `UserService`, `VoucherService`, `Pages/Shop*.razor`, `User_Voucher*.razor`, `Admin.razor` | `FamilyService`; family management and listening catalogue | Implemented: optional shop, earned credit grants, one-use vouchers, one-time album unlocks and an auditable ledger. PostgreSQL concurrency checks prevent double redemption and overspending. |
| Configure one server-wide cloud login and filesystem library | Reference README, `Startup.cs`, `docker-compose.yml` | Linked-account UI, database storage and optional S3 | Partial by design. Preserve BoxieHub's account/storage choices; do not replace them with a shared environment-variable password. |
| Multiple linked cloud accounts and default selection | No equivalent management UI found; reference config uses one cloud login | `Components/Pages/Tonies/AddAccount.razor`, `ManageAccounts.razor`; `TonieCredential` | BoxieHub differentiator. Multiple credentials are stored; ordinary sync uses the default credential. Simultaneous aggregation across accounts is not established. |
| YouTube videos/playlists, RSS podcasts and subscriptions | No equivalent found in inspected reference UI/services | Library import pages; `Services/Import`; saved podcasts and episode cache | Preserve BoxieHub differentiators. Existing tests cover service/mock workflows; live source availability is separate. |
| Search, category/tags, editable metadata, preview and reusable media | Reference primarily browses filesystem folders | Library index/details and media services | Preserve BoxieHub differentiators. |
| Edit/reorder/delete Tonie chapters and use local custom artwork | Reference upload replaces chapter list; no comparable chapter editor found | Tonie details and `TonieService` | Preserve BoxieHub differentiators; physical-device acceptance remains open. |
| Durable jobs, progress/history, notifications, feedback and restart recovery | Reference upload executes through page requests and JSON mappings | Import/upload processors, upload pages, active layout toast UI, feedback | Preserve BoxieHub differentiators and existing no-duplicate-upload recovery rules. |

## Implemented cleanup in this release

- Reproduced the exact zero-expiration exception with a mocked 300-second HTTP
  response, then fixed cache validity for both short and long tokens.
- Reject invalid token responses before cache use and avoid logging OAuth
  response bodies.
- Replace raw Tonies-page stack traces with retry and a support reference.
  Failed loading no longer simultaneously claims that no Tonies exist.
- Scope cached lists/details and local image changes to household membership.
  Establish membership from authenticated upstream household discovery and
  preserve another member's household when unlinking an account.
- Retain existing imports, storage providers, account management, chapter
  editing, jobs, recovery, notifications and feedback.

## Parity implementation and acceptance

The implementation now covers the requested album, current-content, child and
optional shop workflows. See `PARITY_IMPLEMENTATION.md` for the product contract
and `PARITY_RELEASE_REVIEW.md` for measured acceptance and remaining limitations.

The independent implementation preserves BoxieHub's existing import, account,
storage, metadata, chapter-management, job and notification capabilities.
Email delivery/password recovery and simultaneous multi-account aggregation
remain outside this parity release. Physical playback requires a Toniebox check.
