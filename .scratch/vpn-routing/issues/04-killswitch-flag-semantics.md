# Decide: kill-switch flag surface and semantics

Type: grilling
Status: resolved
Blocked by: 01
Map: ../map.md

## Question

Given gluetun's firewall mechanics (ticket 01): decide the exact operator-facing flag (name, e.g. `VPN_KILLSWITCH`; where it lives — env on the vpn service in `docker-compose.vpn.yml`), the precise gluetun settings each value maps to, how the LAN exception for inbound 8080 is expressed in both modes, and the documented behavior when the tunnel drops with the switch OFF. Charting already fixed: default ON when VPN is enabled; OFF = accepted-risk mode.

## Answer

Decided with the user (grilling session, 2026-08-28):

1. **Flag: `VPN_KILLSWITCH`, values `on`/`off`, default `on`.** Operator sets it in `.env`; the override maps it via compose substitution — `FIREWALL_ENABLED_DISABLING_IT_SHOOTS_YOU_IN_YOUR_FOOT=${VPN_KILLSWITCH:-on}` on the vpn service. Gluetun's scary var name stays visible in the compose file (warning intact); values pass straight through with no translation layer.
2. **LAN exception: `.env` var `LAN_SUBNET`, default `192.168.0.0/16`**, wired as `FIREWALL_OUTBOUND_SUBNETS=${LAN_SUBNET:-192.168.0.0/16}`. Broad multi-range defaults rejected because `10.0.0.0/8` frequently overlaps WireGuard tunnel ranges (which gluetun rejects); docs tell 10.x/172.16.x-LAN operators to set it, with the don't-overlap-the-tunnel caveat. `FIREWALL_INPUT_PORTS=8080` is hardcoded in the override, not operator-facing. With the kill switch OFF both are inert (no firewall rules at all) — documented, not special-cased.
3. **Health gate kept in both modes.** `depends_on: condition: service_healthy` stays unconditional: OFF means "keep torrenting if the tunnel drops mid-run" (availability trade-off), not "start before the tunnel exists". One uniform override file; the app always waits for a healthy tunnel at startup.
4. **Tunnel-drop docs for OFF, committed verbatim:** no firewall rules; routing prefers the tunnel while up; on drop, traffic egresses over the raw network (real IP exposed to peers/trackers) until gluetun's health loop restores the tunnel; the forwarded port goes dead meanwhile (the poller keeps retrying per ticket 03); OFF framed as accepted-risk mode with an explicit "your IP will leak during drops" warning. No app-side behavior hangs on the flag.
