# Extension protocol (BEP 10) in the peer stack

Type: task
Status: resolved
Blocked by: 01

## Question

Implement the BEP 10 extension protocol in the engine: advertise support in the handshake reserved bytes (`src/Torrential/Peers/HandshakeService.cs` currently reads and discards them), exchange the extended handshake (message id 20, `m` dictionary, `metadata_size`), track each peer's negotiated extension ids, and route incoming extended messages to registered extension handlers. ut_metadata itself lands in later tickets; this ticket delivers the plumbing plus tests.

Wire details come from the Answer on [Research: BEP 10 + BEP 9 wire details](01-research-bep9-bep10-wire-details.md).

## Answer

Implemented BEP 10 plumbing in `src/Torrential` (TDD; 15 new tests, all green). Seams tested: handshake reserved-byte advertisement, `PeerExtensions.SupportsExtensionProtocol`, the extended-handshake codec, and `PeerWireClient` dispatch/send over in-memory pipes.

**What landed:**

- **Advertisement**: `HandshakeData.Create` (`src/Torrential/Peers/PeerPackets.cs`) sets `reserved[5] |= 0x10`; `PeerExtensions.SupportsExtensionProtocol` reads the peer's bit. The near-duplicate `HandshakeData` in `Torrential.Core` was left untouched — only the sample project references that assembly.
- **Codec + state** (new `src/Torrential/Peers/ExtensionProtocol.cs`): `ExtendedHandshake.CreatePacket(messageIds, metadataSize?)` / `TryParse` (BencodeNET, matching existing usage), `PreparedExtendedMessage.Create(extendedId, payload)` for framing, `ExtensionProtocolState` holding the peer's `m` map + `MetadataSize` with BEP 10 re-handshake merge semantics (id 0 disables; omitted keys persist), and the `IExtensionMessageHandler` interface (`Name` + `HandleAsync(client, payload)`).
- **Per-peer tracking + dispatch** (`PeerWireClient`): `RegisterExtensionHandler` assigns local ids from 1 in registration order; incoming id-20 messages route by *our* advertised id, ext-id 0 applies the peer's handshake to `PeerExtensionProtocol`, unknown ids are logged and ignored (not fatal); malformed handshakes are ignored with a warning. `SendExtendedHandshake(metadataSize?)` advertises registered handlers; `TrySendExtended(name, payload)` sends with the *peer's* id and returns false when the peer hasn't advertised the extension.
- **Wiring**: `IPeerWireConnection` gained `Extensions`/`SetExtensions` (implemented in `PeerWireSocketConnection`); `PeerConnectionManager` stores the handshake's extensions on both inbound and outbound paths; `PeerSwarm.AddToSwarm` sends the extended handshake immediately after the BT handshake (before the bitfield) when the peer advertised support.

**For tickets 05/06**: implement `IExtensionMessageHandler` ("ut_metadata"), register it before `ProcessMessages`, read `PeerExtensionProtocol.MetadataSize` for the requesting side, and re-send `SendExtendedHandshake(metadataSize)` once metadata is validated for the serving side. The test harness in `test/Torrential.Tests/PeerWireClientExtensionTests.cs` (`FakePeerWireConnection` over `Pipe`s + `RecordingExtensionHandler`) is the pattern for fake-peer tests.

**Suite status**: full run is 149 passed / 8 failed; the 8 are pre-existing environmental failures (live tracker announces in `HttpTrackerTests.SuccessfulAnnounce`, and `TorrentFileService.BuildPathCache` NREs hitting `SalvageOnAddRegressionTests`/`PerTorrentCompletedPathTests`) in code this ticket never touched. Changes are uncommitted in the working tree.
