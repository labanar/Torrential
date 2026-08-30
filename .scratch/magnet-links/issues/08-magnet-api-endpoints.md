# Magnet API endpoints

Type: task
Status: resolved
Blocked by: 07

## Question

Expose the magnet flow over the web API (`src/Torrential.Web/Program.cs`): an add-magnet endpoint (JSON body, alongside `/torrents/add` and `/torrents/add-url`), synchronous validation errors per the failure-policy decision, and torrent list/detail responses that carry the awaiting-metadata state per the representation decision so both UIs can render it. Update the Swagger surface and any shared response contracts both UI clients consume.

## Answer

Implemented 2026-08-29. Verified live against the running app (add → list/get/detail → stop → start → delete, plus every rejection path); solution builds clean, engine suite unchanged (211 passed / same 8 pre-existing environmental failures). Changes uncommitted in the working tree alongside 04–07's.

**What landed (all in `src/Torrential.Web`):**

- **`POST /torrents/add-magnet`** — JSON body (`TorrentAddFromMagnetRequest`: `magnetUri`, optional `completedPath`, `desiredSeedTimeDays`; no file selection — magnets auto-select all on arrival). Delegates to ticket 07's `TorrentAddMagnetCommand`. Rejections are synchronous `400`s in the existing `{ error: { code, message } }` shape with codes `InvalidMagnet`, `UnsupportedMagnet` (v2-only), `NoPeerSources`, `AlreadyAdded`; success is `202 Accepted` with `{ infoHash, name }` and a `/torrents/{infoHash}` location, mirroring `/torrents/add-url`.
- **List / get / detail render pending magnets** instead of skipping cache-missing rows: when the metadata cache misses and the row has a `MagnetUri`, the response is built from the DB row + engine — name from the magnet's `dn` (or full hex hash), `status` as sole discriminator (`FetchingMetadata` / `Stopped`, from the status cache with the row as fallback), zeros for sizes/progress/rates, peers live from `IMagnetMetadataFetcher.GetPeers`, detail adds an empty file list, a zero `bitfield`, and the row's path/dates. Shared helpers `BuildPendingMagnetSummary` / `BuildPendingMagnetDetail` / `MapPeerSummaries` at the bottom of `Program.cs`. Rows without a magnet URI keep the old skip behavior (legacy orphans).
- **Existing DTOs untouched** per the representation decision — `TorrentSummaryVm`/`TorrentDetailVm` already carry `Status` as a string, so the wire contract only gained a new status value and a new endpoint. Swagger picks both up from the minimal-API surface automatically.
- **Mobile contract**: `"FetchingMetadata"` added to the `TorrentStatus` union in `src/torrential-mobile/src/api/types.ts` (type only; rendering is [Mobile magnet wire-up](10-mobile-magnet-wireup.md)).

**Smoke-test transcript highlights** (live app): invalid → `InvalidMagnet`; v2-only → `UnsupportedMagnet`; source-less → `NoPeerSources`; valid add → `202 {"infoHash":"0123…4567","name":"Smoke Test"}`; list/get/detail all show `"status":"FetchingMetadata"` with zeros + empty files/bitfield; stop → `Stopped`; start → `FetchingMetadata`; duplicate → `AlreadyAdded`; delete → gone.

**Notes for downstream tickets:**

- [Web UI magnet mode](09-web-ui-magnet-mode.md) / [Mobile magnet wire-up](10-mobile-magnet-wireup.md): post `{ magnetUri }` to `/torrents/add-magnet`; a `400` body's `error.message` is user-ready copy, `error.code` is stable for branching. The row's only discriminator is `status === "FetchingMetadata"`.
- [Indexer magnet routing](11-indexer-magnet-routing.md): route magnet `DownloadUrl`s through `TorrentAddMagnetCommand` directly (server-side) rather than the HTTP endpoint.
- Heads-up: running the web project via `dotnet run` uses `launchSettings.json`, which pins `APP_DATA_PATH=E:\torrential` (the dev DB) regardless of environment overrides — my smoke test therefore applied the `AddMagnetUri` migration to that dev DB (additive/nullable, would have applied on next start anyway) and cleanly deleted its test torrent.
