# VPN-Routed Torrent Traffic

Label: wayfinder:map

## Destination

A spec at `.scratch/vpn-routing/spec.md`, ready to hand to an implementation session: a gluetun VPN sidecar in a `docker-compose.vpn.yml` override that routes all app-container traffic through WireGuard (preferred) or OpenVPN (legacy) from a user-mounted `wg0.conf`/`.ovpn`, with a kill-switch flag defaulting on, a LAN exception for the web UI on 8080, and dynamic inbound port forwarding wired into Torrential's peer listen port.

## Notes

- Domain: Docker/compose networking + the .NET torrent engine's listen-port plumbing (`src/Torrential*`).
- Tracker: local markdown (`docs/agents/issue-tracker.md`); this effort lives in `.scratch/vpn-routing/`.
- Planning effort: tickets resolve decisions; the only artifact produced is the spec (the destination itself).
- Settled during charting (pre-ticket decisions):
  - WireGuard preferred, OpenVPN as legacy fallback ("Wireshark" in the original ask = WireGuard).
  - Gluetun sidecar (`network_mode: service:<vpn>`), not VPN baked into the app image.
  - All app-container traffic routes through the tunnel; explicit LAN exception for inbound 8080 (web UI).
  - Kill switch: env flag, default ON whenever VPN is enabled; OFF = accepted-risk mode (torrenting continues over the raw network if the tunnel drops), documented as such.
  - Provider interface: generic custom-config mode only (mounted `wg0.conf` / `.ovpn`); no per-provider env plumbing.
  - Inbound port forwarding is in scope — the one place the app itself changes.
  - Non-VPN deployment coexists via a `docker-compose.vpn.yml` override file; base compose and the Playwright E2E flow stay untouched.

## Decisions so far

- [Task: write the spec](issues/05-write-spec.md): the destination reached — [`spec.md`](spec.md) consolidates every decision into the compose override, `.env` surface, auth template, three app changes, docs outline, and acceptance criteria. **No open tickets remain; this map is complete.**
- [Decide: kill-switch flag surface and semantics](issues/04-killswitch-flag-semantics.md): `.env` flag `VPN_KILLSWITCH` (default `on`) substituted into gluetun's firewall-disable var; LAN exception via `LAN_SUBNET` (default `192.168.0.0/16`) + hardcoded `FIREWALL_INPUT_PORTS=8080`, inert when OFF; health gate unconditional in both modes; OFF documented as accepted-risk with an explicit IP-leak-during-drops warning.
- [Research: Torrential's listen-port and network configuration](issues/02-research-torrential-listen-port.md): TCP-only listener bound to `IPAddress.Any` on a settings-DB port (default 6881, `settings/tcp` API); rebind-on-change exists but is lazy (needs a wakeup signal for dynamic gluetun forwarded-port), no DHT/uTP/proxy/interface-binding anywhere, so routing via the sidecar needs zero app changes.
- [Decide: how Torrential learns and applies the forwarded port](issues/03-port-forwarding-integration.md): in-app .NET poller hits gluetun's `GET /v1/portforward` (enabled by `GLUETUN_CONTROL_URL` + `GLUETUN_API_KEY`, operator-authored auth `config.toml` from a template) and write-throughs the port via `SaveTcpListenerSettings`; runtime rebind with the `TcpPeerListener` wakeup fix in scope, graceful degradation when forwarding is unavailable, and the UDP announce `port: 0` bug fix named as an in-scope prerequisite.
- [Research: gluetun custom-provider mechanics](issues/01-research-gluetun-custom-mode.md): custom mode consumes a mounted `/gluetun/wireguard/wg0.conf` (endpoint must be an IP) or `.ovpn` via `OPENVPN_CUSTOM_CONFIG` + `OPENVPN_USER/PASSWORD`; kill switch is on by default and only `FIREWALL_ENABLED_DISABLING_IT_SHOOTS_YOU_IN_YOUR_FOOT=off` disables it; 8080 publishes on the gluetun service with `FIREWALL_OUTBOUND_SUBNETS` as the LAN exception; port forwarding works in custom mode only for PIA/Proton/PP/PrivateVPN via `VPN_PORT_FORWARDING_PROVIDER`, port exposed via forwarded-port file or authed `GET /v1/portforward`; DNS (DoT) and IPv6-block defaults are leak-safe, and the image's built-in healthcheck supports `service_healthy` depends_on.

## Not yet specified

(empty — the operator docs / migration story graduated into [Task: write the spec](issues/05-write-spec.md) once the kill-switch and port-forwarding decisions fixed the spec's shape; DNS/IPv6 leak handling was cleared earlier by [Research: gluetun custom-provider mechanics](issues/01-research-gluetun-custom-mode.md).)

## Out of scope

- VPN status surfacing in the web UI (tunnel state, external IP, forwarded port) — parked for a future effort (decided during charting).
- Native gluetun provider support (`VPN_SERVICE_PROVIDER=<name>` env plumbing) — ruled out in favor of custom-config-only (decided during charting).
