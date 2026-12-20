# CreativeManager parity and workflow acceptance

The requested outcome is all workflows in CREATIVE_MANAGER_PARITY.md, with
picture-first, mobile-friendly navigation and all existing BoxieHub features retained.
Implementation is independent of the reference source.

## Product flows

- Home leads to albums, Tonies, family listening, and adding audio.
- Albums are nested collections with ordered, reusable library tracks, an optional
  cover inherited from a parent, and a hidden flag for the family catalogue.
- Album upload: choose album, choose an accessible Tonie, explicitly choose append
  or replace, review covers/order/capacity, confirm once, follow durable progress.
  Stage all files before one chapter-list update. Recheck changed cloud content,
  capacity, ownership and child assignments before applying. Never silently replay
  an uncertain cloud mutation. Wait for transcoding and show errors truthfully.
- Tonies show confirmed album associations separately from pending uploads.
- Parent-authenticated family profiles have avatars and explicit Tonie assignments.
  Selecting a profile replaces the browser's authentication cookie with a restricted
  listener principal. Parent controls require signing in again. All profile operations
  enforce ownership, the signed listener identity, and assignment server-side.
- Optional family shop: parent sets album prices, grants earned credits, creates
  one-use vouchers, and sees a ledger. Children redeem vouchers and unlock albums
  once, then reuse them. Disabled by default; ordinary parent workflows stay available.
  Balance updates, redemption and purchases must be atomic under concurrent requests.
- Keep accounts, storage, individual tracks, metadata, chapter editing, imports,
  subscriptions, job history, notifications and feedback accessible.
- Mobile-first Bootstrap home: show the family's real album collection, library
  totals, quick actions, first-use guidance and a phone navigation dock.
- Import entry points use explicit preview/load actions, visible progress and
  completed library results. Device audio crosses the server boundary once;
  server analysis recovers duration when browser codecs/metadata cannot.
- Storage settings report the configured provider and actual library usage.
  Tower already runs PostgreSQL 17 with persistent host storage. Database-backed
  audio is usable without S3 or a second storage container. Keep configured
  S3-compatible deployments supported; do not install unused infrastructure.

## Required evidence

Automated service and component coverage for isolation, album order/cycles/covers,
capacity, confirmation changes, cancellation/recovery, transcoding, and credit
concurrency. Fresh and upgrade PostgreSQL migration checks, desktop/mobile browser
checks, and reviewed release artifacts. Real cloud upload and physical playback
remain explicitly recorded acceptance limits until actually exercised.
