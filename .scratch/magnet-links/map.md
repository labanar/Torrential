# Map: Magnet link support

Label: wayfinder:map

## Destination

Magnet-link adds shipped end-to-end and working in the real app: a user pastes a v1 magnet into the web UI, the mobile app, or the API (or an indexer hands one over), the torrent appears in the list immediately in an awaiting-metadata state, the engine discovers peers via the magnet's trackers, fetches the info dictionary over the peer wire (BEP 10 extension protocol + BEP 9 ut_metadata), and the torrent transitions into the normal download lifecycle with all files auto-selected. Torrential also serves metadata to requesting peers, and pending magnets survive restart.

## Notes

- **Execution override**: this map carries implementation through to working code, not just a spec (charting decision). Task tickets build; decision tickets still resolve before the tasks they block.
- Engine work should follow the `tdd` skill where practical; UI tickets must verify with the screenshot flow in CLAUDE.md (review dark mode first). Web and mobile keep the green-on-dark palette.
- Use CONTEXT.md vocabulary; the canonical term for a torrent awaiting metadata is decided by [Metadata-less torrent representation](issues/03-metadata-less-torrent-representation.md), then added to the glossary.
- Settled during charting (no tickets behind these):
  - Peer discovery is **trackers-only** — the magnet's `tr=` params via the existing HTTP+UDP tracker clients. A magnet with no usable trackers fails with a clear error.
  - **v1 (`btih`) magnets only** (hex and base32). Hybrid magnets work via their v1 hash; v2-only (`btmh`) magnets are rejected with a clear error.
  - **Add-then-resolve UX**: the torrent appears immediately and fills in when metadata arrives; no blocking preview.
  - When metadata arrives, **all files are auto-selected and download starts**; the existing per-file select endpoint handles deselection.
  - The **serving side** of metadata exchange is in scope.
  - The web add dialog **mirrors the mobile three-mode pattern** (magnet / file / URL) with a `dn=`-based lightweight preview.
  - Indexer results whose `DownloadUrl` is a `magnet:` URI **route through the magnet-add path** (today they crash the byte download in RssClient/TorznabClient).
  - Pending magnets **persist (info-hash, display name, trackers) and resume** fetching on startup.

## Decisions so far

<!-- one line per closed ticket: - [title](issues/NN-slug.md): gist -->
- [Research: BEP 10 + BEP 9 wire details](issues/01-research-bep9-bep10-wire-details.md): advertise via reserved[5]|=0x10 (both directions), extended handshake (id 20/0) carries `m` + `metadata_size`, ut_metadata moves the info-dict in 16KiB pieces with raw bytes appended after the bencoded header, validate SHA-1 against btih before trust, reject-serve until metadata is complete; full wire detail in research/bep9-bep10-wire-details.md.
- [Metadata fetch failure policy](issues/02-metadata-fetch-failure-policy.md): reject synchronously only for malformed/v2-only/source-less magnets; otherwise retry indefinitely with no error state; start/stop/delete apply uniformly; the wait surfaces as status + peer count in the row and normal tracker results in the detail pane.
- [Metadata-less torrent representation](issues/03-metadata-less-torrent-representation.md): "fetching metadata" is the canonical state — a new `TorrentStatus.FetchingMetadata` on the existing Torrents row plus a nullable magnet-URI column (one migration); boot gains a DB load path for pending rows; existing DTOs reused with the status string as sole discriminator (name = dn or full hex hash, zeros elsewhere, live peers); duplicate adds get a synchronous "already added" guard in the shared path, fixing the pre-existing clobber bug.
- [Extension protocol (BEP 10) in the peer stack](issues/04-extension-protocol-handshake.md): implemented — handshake advertises reserved[5]|0x10, extended-handshake codec + per-peer id state in new `Peers/ExtensionProtocol.cs`, `PeerWireClient` routes id-20 messages to handlers registered via `RegisterExtensionHandler` and sends with the peer's ids (`TrySendExtended`); wired through `PeerConnectionManager`/`PeerSwarm`; 15 tests incl. a pipes-based fake-peer harness for 05/06 to reuse.
- [ut_metadata: requesting side](issues/05-ut-metadata-requesting.md): implemented — `UtMetadata` codec + `UtMetadataRequester` (sequential per-peer fetch: piece-size rules, stall timeout, SHA-1 validation of the exact bytes) and `MetadataExchange.TryFetchFromPeersAsync` for peer failover, in `Peers/UtMetadata.cs`; `TorrentMetadataParser.FromInfoDictionary` yields metadata identical to the .torrent path; retry-across-announces cadence deferred to [Magnet add engine flow](issues/07-magnet-add-engine-flow.md); 13 tests.
- [ut_metadata: serving side](issues/06-ut-metadata-serving.md): implemented — raw info dict now captured on `TorrentMetadata.InfoDictionary` (verified vs info-hash, JSON-persisted; legacy files can't serve), `UtMetadataServer` answers requests with 16KiB pieces + out-of-range/flood-control rejects, requester now rejects requests while fetching (BEP 9 MUST), `PeerSwarm` registers the server and advertises `metadata_size` when servable; 10 tests.
- [Magnet add engine flow](issues/07-magnet-add-engine-flow.md): implemented — `MagnetLink` parser (**x.pe honored** — source-less means no tr AND no x.pe), `MagnetUri` column + `FetchingMetadata` status (one migration), `MagnetMetadataFetchService` (own announce/dial/fetch loop outside the metadata-centric swarm, 60s cadence, indefinite retry, private stub cache) + `MagnetCompletionService` hand-off into the normal auto-start lifecycle, duplicate-add guard in the shared path (clobber bug fixed), uniform start/stop/delete + boot resume; peers for pending magnets come from `IMagnetMetadataFetcher.GetPeers`; 39 tests.
- [Magnet API endpoints](issues/08-magnet-api-endpoints.md): implemented — `POST /torrents/add-magnet` (JSON; synchronous 400s with codes `InvalidMagnet`/`UnsupportedMagnet`/`NoPeerSources`/`AlreadyAdded`, 202 + `{infoHash, name}` on success), list/get/detail now render pending magnets (status string sole discriminator, zeros, live fetch peers, empty files + zero bitfield in detail) instead of skipping them, `"FetchingMetadata"` added to mobile's `TorrentStatus` union; verified live against the running app end to end.
- [Web UI magnet mode](issues/09-web-ui-magnet-mode.md): implemented — new three-tab `AddTorrentModal` (Magnet / .torrent file / URL, mirroring mobile; the "+" button previously went straight to a file picker) with `dn=` preview card + server error messages shown verbatim, `FetchingMetadata` rows get a spinner/badge/"fetching metadata from peers" line, detail pane gets waiting-for-metadata empty states; verified via dark-mode Playwright screenshots (2 new specs), green palette kept.
- [Mobile magnet wire-up](issues/10-mobile-magnet-wireup.md): implemented — "backend doesn't support magnets" footnote gone, magnet tab submits via new `addMagnetLink` (`/torrents/add-magnet`) with server 400 `error.message` shown verbatim, `dn=` preview card matches web's copy, `FetchingMetadata` maps to an active green "Fetching metadata" tag with live peer count, list row swaps the zero-bytes line for fetching copy, detail Files/pieces get waiting-for-metadata states; `tsc --noEmit` clean (no emulator run — contract verified live in ticket 08).
- [Indexer magnet routing](issues/11-indexer-magnet-routing.md): implemented — magnet `DownloadUrl`s branch at the endpoint seam (`/torrents/preview-url` + `/torrents/add-url`, the single choke point; no RSS auto-add service exists, and the indexer clients never see magnets), via new `MagnetLink.IsMagnetUri` (scheme-only, so v2-only magnets get the magnet error) and `MagnetAddValidation` (accept/reject + messages extracted from the handler, shared with preview); add-url returns the add-magnet contract, preview returns `IsMagnet: true` with dn-name and no files, and the preview modal drops the file picker for magnets; 11 tests + live endpoint verification + a new dark-mode screenshot spec.

## Not yet specified

<!-- empty: all remaining work is ticketed -->

## Out of scope

- **DHT (BEP 5)**: trackerless magnets don't work in this effort; DHT is its own future map.
- **BitTorrent v2 / `btmh`**: an engine-wide hashing change unrelated to magnets specifically.
- **PEX**: the extension protocol opens the door, but peer exchange is discovery work beyond this destination.
- **"Awaiting selection" paused state**: rejected during charting in favor of auto-starting all files.
