# Research: Torrential's listen-port and network configuration

Type: research
Status: resolved
Map: ../map.md

## Question

How does Torrential (the .NET backend in this repo) configure its torrent networking today? Specifically:

1. **Peer listen port**: where the inbound TCP (and uTP, if present) listen port is defined; is it a setting, a constant, or env-driven? File paths and the flow from configuration source to socket bind.
2. **Settings flow**: how settings generally reach the app (env vars, appsettings, settings DB/API) — the existing pattern any new VPN-related setting should follow. Note `APP_DATA_PATH` is already env-driven in compose.
3. **Runtime rebind**: can the listen port change at runtime (rebind without restart), or does a port change require a process restart? What would dynamic port application entail?
4. **Outbound announce/DHT**: where tracker announces (HTTP/UDP) and DHT (if implemented) live, and whether anything binds to a specific interface or address today.
5. **Existing hooks**: any existing proxy/VPN/interface-binding support, however partial.

## Answer

Full findings: `docs/research/torrential-listen-port.md` on branch `research/torrential-listen-port` (commit abdc915). Summary:

1. **Listen port**: TCP only — no uTP, no DHT, no PEX. `TcpPeerListenerBackgroundService` (`src/Torrential/Peers/TcpPeerListener.cs`) binds `TcpListener(IPAddress.Any, port)`. Port comes from persisted `TcpListenerSettings { Enabled, Port }` (default 6881, `src/Torrential/TorrentialDb.cs:155-174`) via `SettingsManager` (`src/Torrential/Settings/SettingsManager.cs`) — a setting, not a constant or env var. Base `docker-compose.yml` publishes only 8080; the peer port is not published today.
2. **Settings flow**: single SQLite `Settings` row at `{APP_DATA_PATH}/torrential.db` with `ISettingsSection<T>` sections, read through `IMemoryCache` by singleton `SettingsManager`; exposed as `GET/POST settings/tcp` etc. in `src/Torrential.Web/Program.cs:462-471`. Env vars (`APP_DATA_PATH`, `DOWNLOAD_PATH`, `COMPLETED_PATH`) act only as first-run defaults — that's the precedent for container-driven values; user knobs go through the settings DB + API.
3. **Runtime rebind verdict**: rebind logic exists (accept loop re-reads settings each iteration, stops/rebinds on port change — `TcpPeerListener.cs:27-39`) but is **lazy**: the loop blocks in `AcceptSocketAsync()` with no settings-change wakeup, so a new port takes effect only after the next inbound connection/error on the old port. Also `WaitForEnabled` loops on a stale settings snapshot (`TcpPeerListener.cs:70-79`), so disabled→enabled never wakes. Dynamic gluetun-forwarded-port application = call `SaveTcpListenerSettings` + add a wakeup signal (cancel the pending accept on save) and fix the stale loop; no restart needed. HTTP announces already pick up a new port within one 60 s announce cycle (`AnnounceService.cs:184,199`).
4. **Outbound**: `HttpTrackerClient` (default `HttpClient`, sends real port) and `UdpTrackerClient` (`new UdpClient(host, port)`, OS routing — and a bug: announces `port: 0`, `UdpTrackerClient.cs:22`). Outbound peer dials in `AnnounceService.cs:55-58` are unbound sockets. Nothing binds a specific interface/address anywhere.
5. **Existing hooks**: none — no proxy, VPN, or interface-binding support. Everything uses OS-default routing, which makes the gluetun `network_mode: service:` sidecar a drop-in; the forwarded-port feed is the only app change required.
