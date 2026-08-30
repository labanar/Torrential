# Mobile magnet wire-up

Type: task
Status: resolved
Blocked by: 08

## Question

Wire the mobile app's existing Magnet tab (`src/torrential-mobile/src/screens/AddSheet.tsx`) to the new add-magnet endpoint: remove the "Magnet links aren't supported by the backend yet" footnote, submit through the API client, surface synchronous validation errors, and render awaiting-metadata torrents in the mobile list per the representation contract.

## Answer

Implemented 2026-08-29. `npx tsc --noEmit` clean. Changes uncommitted in the working tree alongside 04–09's. Verification is typecheck + contract match against the endpoint behavior [Magnet API endpoints](08-magnet-api-endpoints.md) already smoke-tested live; no device/emulator run in this session.

**What landed (all in `src/torrential-mobile/src`):**

- **`api/client.ts`** — new `addMagnetLink(magnetUri)` posting `{ magnetUri }` to `/torrents/add-magnet`; on a 400 it parses the `{ error: { code, message } }` body and throws the server-written `message` (fallback "Failed to add magnet link."). `api/types.ts` `ApiResponse.error` gained the `message?` field (the `TorrentStatus` union already had `"FetchingMetadata"` from ticket 08).
- **`screens/AddSheet.tsx`** — footnote removed; Add enables once the input is magnet-shaped (`magnet:?` prefix, same check as web); magnet adds submit via `addMagnetLink` and show the server's error copy verbatim (other modes keep the generic message); the `dn=` preview card now appears for any magnet-shaped input ("Unnamed torrent" fallback) with the web dialog's "name and files appear once metadata arrives" meta line.
- **`status.ts`** — `FetchingMetadata` maps to a new `fetching` UI status: label "Fetching metadata", green `accent` tag, `active: true` (pause icon — stop applies uniformly per the failure policy). Because `fetching` ≠ `stopped`, the row and detail automatically show the live fetch peer count, and the torrent counts as active in the header pills.
- **`screens/HomeScreen.tsx`** — a fetching card replaces the meaningless "0.0% · 0 B of 0 B" line with "Fetching metadata from peers — size and files appear once it arrives" (web row's copy).
- **`screens/DetailScreen.tsx`** — Files tab and the Overview pieces card show "Waiting for metadata — …" empty states while fetching (mirroring web's detail pane); Overview stats and Peers tab work as-is with the zeros + live peers the API returns.
