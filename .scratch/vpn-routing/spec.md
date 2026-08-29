# Spec: VPN-Routed Torrent Traffic (gluetun sidecar)

Status: ready for implementation
Map: [VPN-Routed Torrent Traffic](map.md) — every decision below links to the ticket that holds its full rationale.

## Summary

Route all of the `app` container's traffic through a WireGuard (preferred) or OpenVPN (legacy) tunnel using a [gluetun](https://github.com/qdm12/gluetun) sidecar, added via a `docker-compose.vpn.yml` override file. The base `docker-compose.yml` and the Playwright E2E flow are untouched; non-VPN deployments keep working with no changes. The tunnel config is a user-mounted `wg0.conf`/`.ovpn` (custom-provider mode only — no per-provider env plumbing). A kill switch defaults ON; the web UI on 8080 stays reachable from the LAN; the VPN provider's dynamically forwarded inbound port is fed into Torrential's peer listen port by a small in-app poller — the only app change, plus two small listener/tracker fixes it depends on.

Decisions this consolidates: [gluetun custom-provider mechanics](issues/01-research-gluetun-custom-mode.md), [Torrential's listen-port and network configuration](issues/02-research-torrential-listen-port.md), [how Torrential learns and applies the forwarded port](issues/03-port-forwarding-integration.md), [kill-switch flag surface and semantics](issues/04-killswitch-flag-semantics.md).

## Deliverable 1: `docker-compose.vpn.yml`

New file at the repo root. Run with:

```bash
docker compose -f docker-compose.yml -f docker-compose.vpn.yml up -d
```

```yaml
services:
  gluetun:
    image: qmcgaw/gluetun:v3
    cap_add:
      - NET_ADMIN
    devices:
      - /dev/net/tun:/dev/net/tun
    environment:
      - VPN_SERVICE_PROVIDER=custom
      - VPN_TYPE=${VPN_TYPE:-wireguard}
      # OpenVPN legacy mode only (ignored under wireguard):
      - OPENVPN_CUSTOM_CONFIG=/gluetun/custom.conf
      - OPENVPN_USER=${OPENVPN_USER:-}
      - OPENVPN_PASSWORD=${OPENVPN_PASSWORD:-}
      # Kill switch (docs: docs/vpn.md). Gluetun's firewall is ON by default;
      # this is the only disable knob it has, and OFF removes ALL rules.
      - FIREWALL_ENABLED_DISABLING_IT_SHOOTS_YOU_IN_YOUR_FOOT=${VPN_KILLSWITCH:-on}
      # LAN exception: return path for LAN clients hitting the web UI.
      # Must not overlap the tunnel subnet.
      - FIREWALL_OUTBOUND_SUBNETS=${LAN_SUBNET:-192.168.0.0/16}
      - FIREWALL_INPUT_PORTS=8080
      # Dynamic inbound port forwarding (off unless a provider is named;
      # only pia / protonvpn / perfect privacy / privatevpn have negotiation code).
      - VPN_PORT_FORWARDING=${VPN_PORT_FORWARDING:-off}
      - VPN_PORT_FORWARDING_PROVIDER=${VPN_PORT_FORWARDING_PROVIDER:-}
    volumes:
      # WireGuard mode: the operator's tunnel config. Endpoint MUST be an IP, not a hostname.
      - ./vpn/wg0.conf:/gluetun/wireguard/wg0.conf:ro
      # OpenVPN legacy mode: uncomment and drop the .ovpn next to it.
      # - ./vpn/custom.conf:/gluetun/custom.conf:ro
      # Control-server auth (Deliverable 3) — required for the port-forward poller.
      - ./vpn/auth-config.toml:/gluetun/auth/config.toml:ro
    ports:
      - "8080:8080"   # web UI publishes here now; the app has no network of its own

  app:
    network_mode: "service:gluetun"
    ports: !reset []   # port publishing is incompatible with network_mode: service:
    environment:
      - APP_DATA_PATH=/app/data
      # Presence of the URL enables the port-forward poller (Deliverable 4).
      - GLUETUN_CONTROL_URL=http://127.0.0.1:8000
      - GLUETUN_API_KEY=${GLUETUN_API_KEY:-}
    depends_on:
      gluetun:
        condition: service_healthy   # unconditional — kept even with VPN_KILLSWITCH=off
```

Notes for the implementer:

- Gluetun's image ships a built-in Docker HEALTHCHECK (HTTP server on `127.0.0.1:9999`), so `service_healthy` works with no healthcheck block. Gluetun also self-restarts the tunnel on failed internal health checks.
- The app's own healthcheck (`curl http://localhost:8080/torrents`) keeps working unchanged under the shared network namespace.
- `ports: !reset []` (Compose spec `!reset` tag) removes the base file's `8080:8080` from `app`; without it, Compose merges the lists and errors because `network_mode: service:` forbids port mappings.
- DNS and IPv6 need no settings: gluetun defaults to a leak-safe DoT forwarder through the tunnel and blocks IPv6. Leave both alone.
- The environment list on `app` in an override **merges** with the base file's, so `APP_DATA_PATH` is restated only for clarity; the two new vars are additive.
- The E2E/Playwright flow never uses this override (its `BASE_URL=http://app:8080` wouldn't resolve under the shared namespace) — that's by design; do not adapt it.

## Deliverable 2: `.env` operator surface

All operator knobs are compose-substitution vars, set in `.env` next to the compose files. Container plumbing stays env-driven; user knobs stay in the settings DB — this table is all plumbing.

| Var | Default | Meaning |
|---|---|---|
| `VPN_TYPE` | `wireguard` | `wireguard` or `openvpn` (legacy) |
| `OPENVPN_USER` / `OPENVPN_PASSWORD` | empty | OpenVPN auth, only for `VPN_TYPE=openvpn` |
| `VPN_KILLSWITCH` | `on` | `off` = accepted-risk mode (see semantics below) |
| `LAN_SUBNET` | `192.168.0.0/16` | LAN CIDR allowed to reach the web UI; must not overlap the tunnel subnet — operators on 10.x/172.16.x LANs must set it |
| `VPN_PORT_FORWARDING` | `off` | `on` to negotiate an inbound port |
| `VPN_PORT_FORWARDING_PROVIDER` | empty | one of `private internet access`, `protonvpn`, `perfect privacy`, `privatevpn` (gluetun's supported set in custom mode; PIA additionally needs `SERVER_NAMES`) |
| `GLUETUN_API_KEY` | empty | API key the app sends as `X-API-Key`; must match Deliverable 3's file |

### Kill-switch semantics (documentation-committed)

- **ON (default):** gluetun's iptables firewall drops all egress except through the tunnel. LAN exception and input port keep the web UI reachable.
- **OFF (`VPN_KILLSWITCH=off`):** gluetun removes **all** firewall rules (`LAN_SUBNET`/`FIREWALL_INPUT_PORTS` become inert — document, don't special-case). Routing still prefers the tunnel while it's up; if the tunnel drops, traffic egresses over the raw network — **your real IP is exposed to peers and trackers** — until gluetun's health loop restores it, and the forwarded port is dead meanwhile (the poller keeps retrying). This is accepted-risk mode and the docs must say so in exactly these terms.
- The health gate is unconditional in both modes: OFF governs mid-run drops, not startup. The app always waits for a healthy tunnel before starting.

## Deliverable 3: gluetun control-server auth template

Gluetun's control server (`127.0.0.1:8000`) requires role-based auth from a mounted `/gluetun/auth/config.toml`. Operator-authored (no generation tooling) — ship this template in the docs; the key must equal `.env`'s `GLUETUN_API_KEY`:

```toml
[[roles]]
name = "torrential"
routes = ["GET /v1/portforward"]
auth = "apikey"
apikey = "<same value as GLUETUN_API_KEY>"
```

Saved at `./vpn/auth-config.toml` per Deliverable 1's mount.

## Deliverable 4: app changes (`src/Torrential*`)

Three changes, all in scope; everything else rides on OS-default routing through the shared namespace and needs no code.

### 4a. Port-forward poller (new background service)

- A .NET `BackgroundService` in `src/Torrential` that starts **only when `GLUETUN_CONTROL_URL` is set**; absent → feature entirely off, listener keeps the settings-DB port.
- Polls `GET {GLUETUN_CONTROL_URL}/v1/portforward` with header `X-API-Key: {GLUETUN_API_KEY}`; response is JSON `{"port": N}`.
- Fixed interval ~30–45 s, immediate first poll, not configurable.
- On a valid non-zero port that differs from current `TcpListenerSettings.Port`: **write-through** via the existing `SettingsManager.SaveTcpListenerSettings` (persisted — one source of truth; the settings→listener→announce flow does the rest). Accepted quirk: the last VPN-assigned port persists after the override is removed.
- Unreachable/auth-failure/port 0: keep the current port, log a warning, retry with backoff. Never crash, never affect app health.

### 4b. `TcpPeerListener` wakeup fix (`src/Torrential/Peers/TcpPeerListener.cs`)

Rebind-on-port-change exists but is lazy: the accept loop blocks in `AcceptSocketAsync()` and only notices a new port on the next inbound connection, and `WaitForEnabled` loops on a stale settings snapshot so disabled→enabled never wakes. Fix: a settings-change signal that cancels the pending accept on save (rebind applies immediately, no restart), and re-read settings in the enabled-wait loop. HTTP announces already pick up the new port within one 60 s announce cycle (`AnnounceService.cs`).

### 4c. UDP announce port bug (`src/Torrential/Trackers/UdpTrackerClient.cs:22`)

Named prerequisite: UDP announces currently send `port: 0`, so peers via UDP trackers can never connect in — silently undermining port forwarding. Announce the real listen port, same as the HTTP tracker client.

## Deliverable 5: operator documentation (`docs/vpn.md`)

Outline to write:

1. **Quick start (WireGuard):** get a `wg0.conf` from your provider, resolve its `Endpoint` hostname to an IP (gluetun requirement), place at `./vpn/wg0.conf`, create `.env`, `docker compose -f ... -f docker-compose.vpn.yml up -d`.
2. **OpenVPN (legacy):** `.ovpn` at `./vpn/custom.conf`, uncomment the mount, `VPN_TYPE=openvpn`, credentials in `.env`.
3. **Kill switch:** the semantics block from Deliverable 2, verbatim warning included.
4. **Port forwarding:** which providers work, the `.env` vars, the auth-config template, how to confirm (app log line + `settings/tcp`).
5. **Migration for existing deployments:** add the override flag to your `up` command — nothing else changes; `APP_DATA_PATH` data, settings DB, and the web UI port carry over; the peer listen port will be overwritten by the forwarded port when forwarding is on. Reverting = drop the override flag.
6. **Verification:** `docker exec` gluetun to check public IP (e.g. `wget -qO- https://ipinfo.io/ip` through the tunnel), confirm web UI reachable from a LAN device, confirm forwarded port appears in `GET settings/tcp`.

## Acceptance criteria

- Base compose alone: behavior identical to today (E2E suite green, no new env required).
- With the override + a valid `wg0.conf`: all app egress exits via the tunnel IP; web UI reachable from the LAN on 8080; with `VPN_KILLSWITCH=on` and the tunnel forced down, no packet leaves on the raw network.
- With forwarding on (e.g. ProtonVPN): within one poll interval of gluetun negotiating a port, `TcpListenerSettings.Port` equals the forwarded port and the listener accepts on it without an app restart.
- With `GLUETUN_CONTROL_URL` unset: no poller activity, no log noise beyond one startup line.
- UDP tracker announces carry the real listen port.

## Out of scope (per the map)

- VPN status surfacing in the web UI (tunnel state, external IP, forwarded port).
- Native gluetun provider support (`VPN_SERVICE_PROVIDER=<name>` env plumbing).
