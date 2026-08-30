# Metadata-less torrent representation

Type: grilling
Status: resolved

## Question

How do the domain model, persistence, and API contracts represent a torrent that has no metadata yet?

To settle with the user (grilling + domain-modeling):

- The canonical glossary term for this state (e.g. "pending magnet", "awaiting metadata") — added to CONTEXT.md when resolved.
- Model shape: a new `TorrentStatus` value on the existing torrent record with nullable metadata-derived fields, versus a separate pending-magnet entity that converts into a torrent when metadata arrives.
- What the torrent list and detail endpoints return for such a torrent (name from `dn=` or the info-hash, zero/unknown sizes, empty file list) — the contract both UIs render from.
- Where the pending state persists (existing settings/torrent DB versus new table/file) and how startup resume finds it.
- Duplicate handling: adding a magnet whose info-hash already exists (as a pending magnet or a full torrent) — mirror whatever `/torrents/add` does today for duplicates.

The outcome unblocks [Magnet add engine flow](07-magnet-add-engine-flow.md) and shapes the API/UI tickets downstream.

## Answer

Grilled 2026-08-29. Code facts that shaped this: boot loads torrents from `{infohash}.metadata` JSON files globbed under download/completed paths (DB supplies only status); the list endpoint skips torrents absent from the in-memory metadata cache; duplicate adds today silently clobber metadata/file-selection files and swallow the PK exception.

- **Canonical term: "fetching metadata"** — the active state of a magnet-added torrent without its info dictionary. A stopped pending magnet just reads "Stopped" (uniform controls). "Pending magnet" is informal shorthand, not a model term. Added to CONTEXT.md.
- **Model shape: same row, new status.** A new `TorrentStatus.FetchingMetadata` enum value on the existing `Torrents` table plus one new nullable column storing the **raw magnet URI** (dn/tr/x.pe re-parse from it on boot); one EF migration. A non-null magnet URI marks a row that may boot without a metadata file: startup gains a second load path — rows in `FetchingMetadata` (or stopped-while-pending: magnet URI non-null, no metadata file found) load from the DB and resume fetching if they were active. When metadata arrives, the normal `.metadata` file is written and the row rejoins the standard lifecycle (auto-start, all files selected).
- **Display name**: `dn=` when present, else the full 40-char hex info-hash, stored/returned as-is; truncation is a per-UI presentation choice.
- **API contract: reuse existing DTOs.** `TorrentSummaryVm.Status = "FetchingMetadata"` is the sole discriminator — no `hasMetadata` boolean. `Name` per above, `TotalSizeBytes`/`Progress` = 0, `Files` empty, `Peers` live and real. The list endpoint stops skipping cache-missing torrents when the row is a pending magnet; mobile's `TorrentStatus` union gains `"FetchingMetadata"`; the web UI's ad-hoc status-string comparisons must handle it.
- **Duplicate adds: guard in the shared add path.** Any add (magnet, .torrent, URL) whose info-hash already exists — pending or complete — returns a synchronous, human-readable "already added" error and touches nothing. This deliberately **fixes the pre-existing silent-clobber bug** on the .torrent/URL paths as part of this effort (scoped in: the guard lands in the shared path regardless). Implementation lives with [Magnet add engine flow](07-magnet-add-engine-flow.md) / [Magnet API endpoints](08-magnet-api-endpoints.md).
