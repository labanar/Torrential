# Research: gluetun custom-provider mechanics

Type: research
Status: resolved
Map: ../map.md

## Question

How does gluetun behave in custom-provider mode, against primary sources (gluetun wiki/docs, repo)? Specifically:

1. **Config intake**: exactly how a user-supplied WireGuard `wg0.conf` and an OpenVPN `.ovpn` are mounted/consumed in `VPN_SERVICE_PROVIDER=custom` mode (paths, env vars, credential handling for OpenVPN auth).
2. **Kill switch**: how gluetun's firewall implements the kill switch; what configuration expresses "kill switch OFF" (i.e. tunnel optional, traffic may fall back to the raw network) — `FIREWALL=off`? something finer? What else does disabling the firewall change?
3. **LAN exception**: how to keep a port published on the gluetun service (Torrential's 8080 web UI) reachable from the LAN while the kill switch is on (`FIREWALL_OUTBOUND_SUBNETS`, `FIREWALL_INPUT_PORTS`, port publishing semantics under `network_mode: service:`).
4. **Port forwarding**: whether/how port forwarding works in custom-provider mode (`VPN_PORT_FORWARDING`, `VPN_PORT_FORWARDING_PROVIDER`); which providers' negotiation methods are usable; how the assigned port is exposed to a companion container (forwarded-port file, control server API — endpoints and auth).
5. **Health & DNS/IPv6 defaults**: the health endpoint companion containers can depend on; default DNS behavior (DoT) and IPv6 stance, and whether either needs explicit settings to avoid leaks.

## Answer

Full findings with citations: `docs/research/gluetun-custom-mode.md` on branch `research/gluetun-custom-mode` (worktree throwaway branch). Compact summary:

1. **Config intake**: WireGuard — mount ini config to `/gluetun/wireguard/wg0.conf` with `VPN_SERVICE_PROVIDER=custom`, `VPN_TYPE=wireguard`; caveat: `Endpoint` must be an IP, not a hostname. OpenVPN — mount `.ovpn` (conventionally `/gluetun/custom.conf`) and point `OPENVPN_CUSTOM_CONFIG` at it; credentials via `OPENVPN_USER`/`OPENVPN_PASSWORD`. `cap_add: NET_ADMIN` required always.
2. **Kill switch**: iptables firewall, on by default; drops all egress except via the tunnel to the VPN server. There is NO plain `FIREWALL=off` — the only disable knob (confirmed in source, `internal/configuration/settings/firewall.go`) is `FIREWALL_ENABLED_DISABLING_IT_SHOOTS_YOU_IN_YOUR_FOOT=off`, which removes ALL firewall rules (no input filtering either); routing still prefers the tunnel while up, traffic can egress raw if it drops — exactly our accepted-risk OFF mode.
3. **LAN exception**: under `network_mode: "service:gluetun"` the `ports: 8080:8080` mapping must move to the gluetun service. Docker-network ingress is allowed by default; for LAN-sourced clients set `FIREWALL_OUTBOUND_SUBNETS=<LAN CIDR>` (must not overlap tunnel range), optionally `FIREWALL_INPUT_PORTS=8080`.
4. **Port forwarding**: works in custom mode via `VPN_PORT_FORWARDING=on` + `VPN_PORT_FORWARDING_PROVIDER=` one of PIA/ProtonVPN/Perfect Privacy/PrivateVPN (only these four have negotiation code; Proton NAT-PMP is the canonical custom+WG case, PIA also needs `SERVER_NAMES`). Port reaches the app via `/tmp/gluetun/forwarded_port` file (deprecated in v4) or control server `GET /v1/portforward` on `127.0.0.1:8000` (all routes now require auth — mount `/gluetun/auth/config.toml` with a role, apikey via `X-API-Key`). Gluetun opens the forwarded port on the VPN side itself.
5. **Health/DNS/IPv6**: image ships a built-in Docker HEALTHCHECK (HTTP server at `127.0.0.1:9999`), so `depends_on: condition: service_healthy` works out of the box; gluetun self-restarts the tunnel on failed checks. DNS defaults to a local DoT forwarder through the tunnel (leak-safe, no settings needed). IPv6 is blocked by default and requires deliberate opt-in — spec should leave it off.
