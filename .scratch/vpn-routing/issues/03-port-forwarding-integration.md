# Decide: how Torrential learns and applies the forwarded port

Type: grilling
Status: resolved
Blocked by: 01, 02
Map: ../map.md

## Question

Given how gluetun exposes the negotiated forwarded port (ticket 01) and how Torrential binds its peer listen port (ticket 02): decide the integration — polling gluetun's control server vs. reading the forwarded-port file; whether the app rebinds at runtime or requires restart; what new setting/env surface this adds; and what happens when port forwarding is unavailable (provider doesn't support it, or OpenVPN mode).

## Answer

Decided with the user (grilling session, 2026-08-28):

1. **Channel: in-app poller against gluetun's control server.** A small .NET background service in Torrential polls `GET /v1/portforward` on `http://127.0.0.1:8000` (reachable directly — the app shares gluetun's network namespace). The forwarded-port file is rejected (deprecated in gluetun v4); an updater sidecar and `VPN_PORT_FORWARDING_UP_COMMAND` push are rejected (extra container / fragile unobservable shell one-liner).
2. **Application: write-through.** The poller calls the existing `SaveTcpListenerSettings` with the forwarded port — one source of truth, the existing settings→listener→announce flow does the rest. Accepted quirk: the last VPN-assigned port persists as the user's setting after the VPN override is removed (harmless).
3. **Runtime rebind, wakeup fix in scope.** Port changes apply without restart. The existing lazy rebind in `TcpPeerListener.cs` gets a settings-change wakeup signal (cancel the pending `AcceptSocketAsync` on save) and the stale `WaitForEnabled` snapshot loop is fixed.
4. **Unavailable = off-by-default, degrade gracefully.** No `GLUETUN_CONTROL_URL` → poller never starts, listener keeps the settings-DB port (outbound-only torrenting still works). Control-server errors or port 0 → keep current port, log a warning, retry with backoff. Never crash, never fail health.
5. **UDP announce `port: 0` bug (`UdpTrackerClient.cs:22`) is in scope** as a named prerequisite fix in the spec — without it the forwarded port is only advertised to HTTP trackers.
6. **Env surface: `GLUETUN_CONTROL_URL` + `GLUETUN_API_KEY`.** Presence of the URL enables the poller; the key is sent as `X-API-Key`. Poll interval fixed in code (~30–45 s, immediate first poll), not configurable. No settings-DB/API surface — this is container plumbing, and env vars are the app's precedent for that.
7. **Gluetun auth `config.toml` is operator-authored** from a copy-paste template in the spec/docs (role granting `GET /v1/portforward`, same key as `GLUETUN_API_KEY`), mounted at `/gluetun/auth/config.toml`. No generation tooling.
