# Indexer magnet routing

Type: task
Status: resolved
Blocked by: 08

## Question

Route indexer results whose `DownloadUrl` is a `magnet:` URI through the magnet-add path instead of the byte download that crashes today (`RssClient`/`TorznabClient` blindly `GetByteArrayAsync` the URL; `IndexerSearchService.DownloadTorrentFileAsync` assumes .torrent bytes). Branch at the appropriate seam so search-result adds and RSS auto-adds both work for magnets, and cover the indexing endpoints that trigger downloads.

## Answer

**Seam chosen: the two URL-consuming endpoints in `Program.cs`** (`/torrents/preview-url` and `/torrents/add-url`), branching on scheme *before* any byte download. This is the single choke point: there is no RSS auto-add background service — search-result adds and RSS-item adds both funnel through these endpoints (web UI integrations page and mobile alike), so the indexer clients (`RssClient`/`TorznabClient`/`TorrentLeechClient`) never see a magnet and stay untouched.

What was built:

- **`MagnetLink.IsMagnetUri`** (`src/Torrential/Torrents/MagnetLink.cs`): scheme-only routing check — a v2-only or malformed magnet still routes to the magnet path so the user gets the magnet-specific error, not "Failed to download torrent file". `TryParse` now trims leading/trailing whitespace (RSS feeds pad link elements), keeping detection and parsing in agreement.
- **`MagnetAddValidation.TryValidate`** (`src/Torrential/Commands/MagnetAddValidation.cs`): the synchronous accept/reject decision (malformed → `InvalidMagnet`, v2-only → `UnsupportedMagnet`, source-less → `NoPeerSources`) extracted from `TorrentAddMagnetCommandHandler`, which now delegates to it — one home for the error codes and user-facing messages regardless of where a magnet arrives.
- **`/torrents/add-url`**: a magnet URL executes `TorrentAddMagnetCommand` via a shared `ExecuteMagnetAdd` helper (also now used by `/torrents/add-magnet`), returning the identical contract: 202 `{infoHash, name}` or 400 with the magnet error codes. `SelectedFileIds` is ignored on this path — magnets auto-select everything when metadata arrives.
- **`/torrents/preview-url`**: a magnet URL previews from the magnet itself (name from `dn=` or hex hash, zero size, empty files, new `IsMagnet: true` on `TorrentPreviewVm`) and rejects up front exactly what the add would reject, so the user learns before confirming.
- **Web UI**: `isMagnet` flows through `TorrentPreviewApiModel`/`TorrentPreviewSummary`; `TorrentFilePreviewModal` drops the file picker for magnet previews and shows "Add Magnet Link" + a metadata-pending note (completed path and seed time still editable). The integrations search → Add → confirm flow now works unchanged for magnet results.

Verification: 11 new unit tests (`test/Torrential.Tests/IndexerMagnetRoutingTests.cs`); all 39 pre-existing magnet handler/parser tests still green after the validation extraction. Verified live against the running app: preview of valid/v2-only/source-less magnets, add via `/torrents/add-url` → 202 + `FetchingMetadata` row, duplicate → 400 `AlreadyAdded`. New dark-mode Playwright spec `magnet-preview-modal-screenshot.spec.ts` (added to the `ui-desktop` project) screenshot-reviewed; all 14 ui-desktop screenshot tests pass. 8 unrelated test failures (HttpTracker announce, salvage/completed-path file IO) reproduce at the clean HEAD baseline — pre-existing environmental, not from this change.
