# Task: write the spec

Type: task
Status: resolved
Blocked by: 03, 04
Map: ../map.md

## Question

Consolidate every decision on this map into `.scratch/vpn-routing/spec.md` — the destination: the `docker-compose.vpn.yml` override (gluetun sidecar, custom wg0.conf/.ovpn mounts, kill-switch flag, LAN exception, health-gated startup), any Dockerfile changes, the port-forwarding integration in the app, and operator documentation notes. Ready to hand to an implementation session.

## Answer

Done (2026-08-28). The spec is at [`.scratch/vpn-routing/spec.md`](../spec.md), consolidating every map decision into five deliverables: the `docker-compose.vpn.yml` override (gluetun sidecar, custom wg0.conf/.ovpn mounts, `ports: !reset []` on the app, unconditional health gate), the `.env` operator surface (`VPN_TYPE`, `VPN_KILLSWITCH`, `LAN_SUBNET`, port-forwarding vars, `GLUETUN_API_KEY`) with committed kill-switch semantics, the gluetun auth `config.toml` template, the three app changes (port-forward poller, `TcpPeerListener` wakeup fix, UDP announce `port: 0` fix), and the `docs/vpn.md` outline including migration and verification steps. Acceptance criteria included; ready to hand to an implementation session.
