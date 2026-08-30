# Torrential

A self-hosted BitTorrent client: a .NET torrent engine with a web UI, deployed via Docker Compose, optionally routed through a VPN sidecar.

## Language

### Torrents & metadata

**Metadata exchange**:
Fetching or serving a torrent's info dictionary over the peer wire via the ut_metadata extension (BEP 9/10), rather than from a .torrent file.
_Avoid_: metadata download, magnet resolution

**Add-then-resolve**:
The magnet add flow where the torrent appears in the list immediately and fills in its name, size, and files once metadata exchange succeeds.
_Avoid_: blocking preview

**Fetching metadata**:
The state of a magnet-added torrent that doesn't yet have its info dictionary; it announces and requests metadata from peers until it succeeds or is stopped/deleted. A stopped one is just "Stopped".
_Avoid_: pending magnet (informal only), awaiting metadata, metadata-less

### Networking & VPN

**Peer listen port**:
The single TCP port Torrential accepts inbound peer connections on, persisted in the settings DB (`TcpListenerSettings`).
_Avoid_: torrent port, incoming port

**Forwarded port**:
The inbound port the VPN provider negotiates and gluetun exposes; when active it becomes the peer listen port via write-through.
_Avoid_: mapped port, NAT port

**Port forward poller**:
The in-app background service that reads the forwarded port from gluetun's control server and write-throughs it into settings.
_Avoid_: port updater, port sync

**Write-through**:
Applying an externally-sourced value by saving it as the persisted setting itself, rather than layering an ephemeral override on top.

**LAN exception**:
The firewall carve-out that keeps the web UI reachable from the operator's local network while the kill switch is on.
_Avoid_: firewall bypass, local access rule

**Kill switch**:
Gluetun's firewall stance that drops all traffic outside the tunnel; ON by default whenever the VPN is enabled.

**Accepted-risk mode**:
The kill switch turned OFF: torrenting continues over the raw network if the tunnel drops, by explicit operator choice.
_Avoid_: unsafe mode, fallback mode
