# Torrential Mobile

A React Native (Expo) client for the Torrential backend, rendered with
`@shopify/react-native-skia` + `react-native-reanimated`. The layout follows
the mobile design handoff (`design_handoff_torrential_mobile` in the design
project), but the palette matches the web UI's dark theme — near-black ground
with the green primary — rather than the handoff's Nocturne purple. All colors
live in `src/theme.ts`.

## Surfaces

- **Home** — global transfer panel (live rates, Skia sparkline, stat pills),
  torrent cards with animated gradient progress bars, pause/resume, FAB.
- **Torrent detail** — Overview (rates, Skia piece map driven by the real
  `BitfieldVm`, stats list), Files (selection posts `FileSelectionRequest`),
  Peers, Limits.
- **Add torrent** — bottom sheet with Magnet / .torrent file / URL modes
  (file + URL are wired to the backend; magnet needs backend support).
- **Settings** — connections, TCP listener, directories, seeding, all wired
  to the `settings/*` endpoints.

## Running

```bash
npm install
npm start          # Expo dev server; press a for Android, i for iOS
```

The backend base URL is `expo.extra.apiBaseUrl` in `app.json`
(default `http://localhost:5142`). A physical device needs the host's LAN IP
there, and that origin may need to be added to the backend CORS policy in
`src/Torrential.Web/Program.cs`.

## Known backend gaps (UI is present, state is app-local)

- Global speed limits (Settings → Speed)
- Per-torrent / per-peer limits (Detail → Limits)
- Magnet link support
