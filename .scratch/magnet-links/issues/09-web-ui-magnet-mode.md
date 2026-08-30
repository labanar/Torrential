# Web UI magnet mode

Type: task
Status: resolved
Blocked by: 08

## Question

Add a Magnet mode to the web add dialog (`src/torrential-ui-vite`), mirroring the mobile three-mode pattern (magnet / file / URL): paste field, lightweight preview from the `dn=` display name plus the download path, add via the new endpoint, and render awaiting-metadata torrents in the list/detail per the representation contract. Verify with the CLAUDE.md screenshot flow (dark mode first); keep the green-on-dark palette.

## Answer

Implemented 2026-08-29. `tsc --noEmit` clean; all 13 ui-desktop Playwright screenshot tests pass (incl. 2 new); dark-mode screenshots reviewed visually per the CLAUDE.md flow — green-on-dark palette intact. Changes uncommitted in the working tree alongside 04–08's.

**What landed:**

- **`components/AddTorrentModal/add-torrent-modal.tsx`** (new) — a three-tab Add dialog (Magnet / .torrent file / URL) mirroring mobile's `AddSheet` mode set. The web previously had no dialog at all: the "+" button went straight to a file picker; it now opens this dialog.
  - **Magnet tab**: multiline paste field; once the input is magnet-shaped, a lightweight preview card shows the `dn=` name (client-parsed, same regex as mobile), a "name and files appear once metadata arrives" hint, and the download path from `/settings/file`. Add posts to `/torrents/add-magnet` via the new `addMagnetLink` in `services/api.ts`; the API's synchronous 400s (malformed / v2-only / source-less / duplicate) surface their server-written `error.message` verbatim in the dialog.
  - **File tab**: hands off to the existing picker + per-file preview modal flow, unchanged.
  - **URL tab**: previews via `/torrents/preview-url` on blur/Enter (name, size, file count), adds via `/torrents/add-url` — mobile's URL flow brought to web.
- **Torrent row** (`pages/torrent/index.tsx`): `FetchingMetadata` renders a sky-blue spinning status icon, a "Fetching metadata from peers — size and files appear once it arrives" line in place of the meaningless "0 Byte of 0 Byte" text, a humanized "Fetching metadata" badge, and the live peer count. Sole discriminator is the status string, per the representation contract.
- **Detail pane** (`pages/torrent/detail-pane.tsx`): Files and Bitfield tabs show "Waiting for metadata — …" empty states when the torrent is in `FetchingMetadata`; Info/Peers work as-is with the zeros the API returns.
- **Screenshot coverage**: `detail-pane-screenshot.spec.ts` mocks gained a `FetchingMetadata` torrent (with one connected peer) plus two new dark-mode tests — `dark-fetching-metadata-detail.png` (row + Files-tab empty state) and `dark-add-magnet-dialog.png` (dialog with pasted magnet + dn preview). Future UI work can regression-check the magnet surfaces from these.

**Note for [E2E magnet flow coverage](12-e2e-magnet-flow-coverage.md)** (now unblocked): the add dialog opens via `button[aria-label="Add"]`, the paste field is `textarea[aria-label="Magnet link"]`, and the Add button is labeled "Add torrent" — stable selectors for the real-flow test.
