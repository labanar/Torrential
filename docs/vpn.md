# VPN-routed torrent traffic (gluetun sidecar)

`docker-compose.yml` runs the full stack: a
[gluetun](https://github.com/qdm12/gluetun) sidecar carrying a WireGuard
(preferred) or OpenVPN (legacy) tunnel, and the app sharing its network
namespace so **all** of the app's traffic goes through the tunnel. A tunnel
config at `./vpn/wg0.conf` is required before first start.

```bash
docker compose up -d
```

The stack can also be started from Visual Studio: set the `docker-compose`
project as the startup project and F5.

All operator knobs are compose-substitution variables set in a `.env` file next
to `docker-compose.yml`:

| Var | Default | Meaning |
|---|---|---|
| `VPN_TYPE` | `wireguard` | `wireguard` or `openvpn` (legacy) |
| `OPENVPN_USER` / `OPENVPN_PASSWORD` | empty | OpenVPN auth, only for `VPN_TYPE=openvpn` |
| `VPN_KILLSWITCH` | `on` | `off` = accepted-risk mode (see [Kill switch](#kill-switch)) |
| `LAN_SUBNET` | `192.168.0.0/16` | LAN CIDR allowed to reach the web UI; must not overlap the tunnel subnet — operators on 10.x/172.16.x LANs must set it |
| `VPN_PORT_FORWARDING` | `off` | `on` to negotiate an inbound port |
| `VPN_PORT_FORWARDING_PROVIDER` | empty | one of `private internet access`, `protonvpn`, `perfect privacy`, `privatevpn` (gluetun's supported set in custom mode; PIA additionally needs `SERVER_NAMES`) |
| `GLUETUN_API_KEY` | empty | API key the app sends as `X-API-Key`; must match the [auth template](#port-forwarding) |
| `APP_DATA_DIR` | `./data` | Host folder mounted at `/app/data` (settings DB, torrent metadata, bitfields, downloads). Point it at an existing data folder to carry state over. |
| `WEB_UI_PORT` | `8080` | Host port the web UI publishes on (container side stays 8080). Set it when another service already uses 8080. |

## Quick start (WireGuard)

1. Get a WireGuard config (`wg0.conf`) from your VPN provider.
2. Gluetun requires the `Endpoint` to be an **IP address, not a hostname** —
   resolve it first (`nslookup <endpoint-hostname>`) and edit the config.
3. Place the config at `./vpn/wg0.conf`.
4. Create `.env` next to `docker-compose.yml` (at minimum set `LAN_SUBNET` if
   your LAN is not in `192.168.0.0/16`):

   ```dotenv
   LAN_SUBNET=192.168.1.0/24
   ```

5. Start:

   ```bash
   docker compose up -d
   ```

The app waits for a healthy tunnel before starting, and the web UI stays
reachable from your LAN at `http://<host>:8080`.

## OpenVPN (legacy)

1. Place your provider's `.ovpn` file at `./vpn/custom.conf`.
2. Uncomment the `./vpn/custom.conf` mount in `docker-compose.yml`.
3. In `.env`:

   ```dotenv
   VPN_TYPE=openvpn
   OPENVPN_USER=your-username
   OPENVPN_PASSWORD=your-password
   ```

## Kill switch

- **ON (default):** gluetun's iptables firewall drops all egress except through
  the tunnel. The LAN exception (`LAN_SUBNET`) and input port 8080 keep the web
  UI reachable.
- **OFF (`VPN_KILLSWITCH=off`):** gluetun removes **all** firewall rules
  (`LAN_SUBNET` and `FIREWALL_INPUT_PORTS` become inert). Routing still prefers
  the tunnel while it's up; if the tunnel drops, traffic egresses over the raw
  network — **your real IP is exposed to peers and trackers** — until gluetun's
  health loop restores it, and the forwarded port is dead meanwhile (the poller
  keeps retrying). This is accepted-risk mode.
- The health gate is unconditional in both modes: OFF governs mid-run drops,
  not startup. The app always waits for a healthy tunnel before starting.

## Port forwarding

Some providers assign a dynamically forwarded inbound port. Torrential polls
gluetun's control server for it and applies it to the peer listen port at
runtime — no restart needed.

Only these providers have port-forward negotiation code in gluetun's custom
mode: `private internet access`, `protonvpn`, `perfect privacy`, `privatevpn`
(PIA additionally needs `SERVER_NAMES`).

1. In `.env`:

   ```dotenv
   VPN_PORT_FORWARDING=on
   VPN_PORT_FORWARDING_PROVIDER=protonvpn
   GLUETUN_API_KEY=<generate a long random string>
   ```

2. Create `./vpn/auth-config.toml` — gluetun's control server requires
   role-based auth. The key must equal `.env`'s `GLUETUN_API_KEY`:

   ```toml
   [[roles]]
   name = "torrential"
   routes = ["GET /v1/portforward"]
   auth = "apikey"
   apikey = "<same value as GLUETUN_API_KEY>"
   ```

3. Restart the stack.

To confirm it's working: the app logs
`Applied VPN forwarded port <port> to TCP listener settings`, and
`GET http://<host>:8080/settings/tcp` shows the forwarded port within one poll
interval (~30 s) of gluetun negotiating it.

If the control server is unreachable, auth fails, or no port is forwarded yet,
the app keeps its current listen port, logs a warning, and retries with
backoff. Outbound-only torrenting keeps working regardless.

## Migration for existing deployments

The VPN sidecar is now part of the base `docker-compose.yml`, so an existing
deployment needs a tunnel config at `./vpn/wg0.conf` (and a `.env` if your LAN
isn't in `192.168.0.0/16`) before its next `docker compose up -d`.
Set `APP_DATA_DIR` in `.env` to your existing data folder so the settings DB
and torrents carry over. Data written by a **native (non-Docker) install**
contains absolute host paths in the settings DB (`Settings` and `Torrents`
tables); rewrite them to `/app/data/...` once before first Docker start, or
re-point the paths in the web UI settings. With
port forwarding on, the peer listen port setting will be overwritten by the
forwarded port; the last VPN-assigned port persists in settings if you later
remove the VPN (harmless — change it in settings if you care).

## E2E test-runner

The Playwright container sits behind the `e2e` compose profile so it is not
part of the normal startup sequence (including Visual Studio F5). Run it with:

```bash
docker compose --profile e2e up playwright
```

It reaches the app via `http://gluetun:8080` (the app lives in gluetun's
network namespace).

## Verification

- **Tunnel is used for egress:**

  ```bash
  docker compose exec gluetun wget -qO- https://ipinfo.io/ip
  ```

  should print your VPN provider's IP, not your ISP's.
- **Web UI reachable:** open `http://<host>:8080` from another LAN device.
- **Forwarded port applied:** `GET http://<host>:8080/settings/tcp` returns the
  port gluetun negotiated (see [Port forwarding](#port-forwarding)).
- **Kill switch:** with `VPN_KILLSWITCH=on` and the tunnel forced down, no
  packet leaves on the raw network.
