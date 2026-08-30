# Magnet add engine flow

Type: task
Status: resolved
Blocked by: 02, 03, 05

## Question

Implement the end-to-end engine flow for a magnet add: parse the v1 magnet URI (hex + base32 `btih`, `dn`, repeated `tr`; reject v2-only with a clear error; decide whether to honor repeated `x.pe=<host:port>` direct-peer params as bootstrap peers — they're in the current BEP 9 text and cost little), persist the pending torrent per the representation decision, announce to the magnet's trackers with the bare info-hash via the existing HTTP/UDP tracker clients, drive the ut_metadata fetch, and on success transition into the normal torrent lifecycle with all files auto-selected and downloading. On startup, resume metadata fetching for persisted pending magnets. Also implement the duplicate-add guard in the shared add path (per the representation decision): any add — magnet, .torrent, or URL — whose info-hash already exists returns a synchronous "already added" error and touches nothing, replacing today's silent clobber of `.metadata`/`.fileselection` files and swallowed PK exception (`TorrentAddCommand.cs`, `Program.cs:114-145`). Failure behavior per [Metadata fetch failure policy](02-metadata-fetch-failure-policy.md); model shape per [Metadata-less torrent representation](03-metadata-less-torrent-representation.md).

## Answer

Implemented 2026-08-29 (TDD; 39 new tests, all green; full suite 211 passed with the same 8 pre-existing environmental failures noted on tickets 04–06). Changes are uncommitted in the working tree alongside 04–06's.

**Decision made here: `x.pe=` direct-peer params are honored** as bootstrap peers. They cost one extra candidate source per fetch round, they're in the current BEP 9 text, and they give [E2E magnet flow coverage](12-e2e-magnet-flow-coverage.md) a clean way to hand the engine a fake peer's address without a tracker stub. Consequence baked into validation: a magnet is "source-less" (synchronous reject) only when it has neither `tr=` trackers nor `x.pe=` peers.

**What landed:**

- **`Torrents/MagnetLink.cs`** — v1 magnet parser: hex + base32 `btih` (hybrid magnets resolve via v1; `btmh`-only → distinct `UnsupportedV2Only` error), `dn`, repeated `tr` (deduped, order kept), `x.pe` incl. bracketed IPv6 (malformed entries skipped, not fatal). `CreateStubMetadata()` builds the zero-piece placeholder the fetch path runs on.
- **DB** — `TorrentConfiguration.MagnetUri` (nullable, stores the raw URI; dn/tr/x.pe re-parse on boot) + `TorrentStatus.FetchingMetadata` (string-stored, no data migration). Migration `20260829000000_AddMagnetUri` is hand-written (dotnet-ef tool/runtime version mismatch); `MagnetUriMigrationTests` proves the chain applies to a fresh DB.
- **`Torrents/MagnetMetadataFetchService.cs`** (`IMagnetMetadataFetcher`) — owns pending magnets end-to-end, deliberately outside PeerSwarm/AnnounceService (both are metadata-centric): per-magnet session announces every `tr=` tracker via the existing HTTP/UDP clients (bare info-hash, `left=16384` sentinel so trackers don't count us as a seed), dials tracker peers + `x.pe` peers (≤5 concurrent attempts, first validated fetch wins), runs BEP 10 handshake + `UtMetadataRequester` per peer, retries on a 60s announce cadence **indefinitely** per the failure policy. Fetch peers live on a private stub-metadata cache — no placeholder leaks into the shared cache. `GetPeers(infoHash)` exposes live fetch connections for [Magnet API endpoints](08-magnet-api-endpoints.md) to render.
- **`MagnetCompletionService`** — the hand-off: sets the magnet's trackers as the announce list, selects all files, runs recovery detection, writes the normal `.metadata` file, registers + auto-starts via `TorrentTaskManager`, flips the row to `Running`. Re-entrant (every step overwrites or no-ops) so a failed completion retries cleanly.
- **`Commands/TorrentAddMagnetCommand.cs`** — synchronous rejects (malformed / v2-only / source-less / duplicate, each with a human-readable message + `TorrentAddError` code), persists the `FetchingMetadata` row with the raw magnet URI, publishes `TorrentAddedEvent` (stub values — UIs hear immediately), starts the fetch. Concurrent same-magnet adds: the PK loser reports `AlreadyAdded`.
- **Duplicate-add guard in the shared path** — `TorrentAddCommandHandler` now fails synchronously with `AlreadyAdded` before touching anything when the info-hash exists (`TorrentAddResponse` gained `Success`/`Error`/`ErrorMessage`), fixing the pre-existing silent clobber of `.metadata`/`.fileselection` + swallowed PK exception. Regression-tested.
- **Uniform controls** — start on a pending magnet resumes fetching (row → `FetchingMetadata`), stop tears the session down (row → `Stopped`, `TorrentStopped` published), delete removes session + row (`DeleteFiles` is a no-op for pending magnets — nothing on disk). Startup resume in `InitializationService`: rows with a magnet URI and no metadata file load from the DB; active ones resume fetching, stopped ones just become visible.
- **`PeerWireClient` tolerance for metadata-less connections** — a peer's real (differently-sized) bitfield now sizes the peer bitfield from the wire instead of killing the read loop, and out-of-range `Have` is ignored instead of tearing down the connection. Without these, most peers would disconnect before serving metadata.
- `AnnounceService` skips torrents with an empty announce list (a resolved x.pe-only magnet is legal) instead of throwing every cycle.

**Notes for downstream tickets:**

- [Magnet API endpoints](08-magnet-api-endpoints.md): `TorrentStatusCache` holds `FetchingMetadata` for active pending magnets; peer lists come from `IMagnetMetadataFetcher.GetPeers`; the list endpoint must stop skipping rows missing from the metadata cache when `MagnetUri != null`. No `TorrentStarted` event fires when a fetch resumes (it would set the status cache to `Running`); surface resume via the add/stop events or polling.
- [E2E magnet flow coverage](12-e2e-magnet-flow-coverage.md): `x.pe=` works — a magnet like `magnet:?xt=urn:btih:<hash>&x.pe=127.0.0.1:<port>` drives the engine straight at a fake serving peer, no tracker stub needed. `MagnetMetadataFetchTests` shows the in-process fake-peer pattern.
- Limitation (acceptable under trackers-only discovery): inbound peers can't seed the fetch — `HandshakeService.HandleInbound` rejects info-hashes absent from the shared metadata cache, so pending magnets fetch over outbound connections only.
