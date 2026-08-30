# Research: BEP 10 + BEP 9 wire details

Type: research
Status: resolved

## Question

What are the exact wire-level requirements to implement the extension protocol (BEP 10) and metadata exchange (BEP 9) in Torrential's peer stack, covering both the requesting and serving sides?

From the primary specs (bittorrent.org: BEP 9, BEP 10, and BEP 3/52 where they bear on validation), surface:

- How support is advertised in the handshake reserved bytes (which byte/bit), and how that interacts with a peer stack that currently just reads and discards reserved bytes (`src/Torrential/Peers/HandshakeService.cs`).
- The extended handshake: message id 20, the `m` dictionary, `metadata_size`, when it's sent, and how per-peer extension message ids are negotiated in each direction.
- ut_metadata messages: `request`/`data`/`reject` dict formats, the 16KiB piece convention, how the `data` payload mixes bencoded header and raw bytes, and edge cases (last piece sizing, peers that advertise no `metadata_size`, oversized metadata).
- Validation: confirming SHA-1 of the assembled info dictionary matches the magnet's info-hash before trusting it, and what to do on mismatch.
- Magnet URI format (also in BEP 9): `xt=urn:btih:` in 40-char hex and 32-char base32, `dn`, `tr` (repeated), and any other params worth honoring or explicitly ignoring.
- Serving side: what a well-behaved responder does (piece responses, rejects when metadata isn't available yet, any flood-control conventions).

Deliverable: findings captured as a Markdown file under `.scratch/magnet-links/research/`, linked from this ticket's Answer.

## Answer

Full findings: [../research/bep9-bep10-wire-details.md](../research/bep9-bep10-wire-details.md)

- **Advertisement**: BEP 10 support = `reserved_byte[5] & 0x10` (handshake byte offset 25). Must be set when sending and checked on receipt; extended messages only flow when both sides advertise it. Torrential currently zeroes all reserved bytes (`PeerPackets.cs:19`, `data.Slice(20, 8).Clear()`) and reads-but-ignores the peer's reserved bytes into `PeerExtensions` (byte 5 = `B6`) via `HandshakeService.ParseHandshake` → `SequenceReaderExtensions.TryReadPeerExtensions`.
- **Extended handshake**: BT message id 20, extended id 0, bencoded dict with `m` (name → locally-chosen id), plus `metadata_size` (BEP 9) and optional `p`/`v`/`yourip`/`reqq`. Ids are per-direction: you send with the id THEY advertised; id 0 = disabled; handshake may be re-sent; unknown keys must be ignored.
- **ut_metadata**: msg_type 0=request/1=data/2=reject; metadata = info-dict only, in 16 KiB pieces (last may be smaller, non-final MUST be 16 KiB). `data` payload = bencoded header dict immediately followed by raw piece bytes outside the bencoding — parser must find where the dict ends. Peer with no `metadata_size` can't be requested from; cap absurd sizes (common practice ~4 MiB).
- **Validation**: SHA-1 over the exact assembled bytes must equal the magnet's btih; never decode-encode roundtrip (BEP 3). On mismatch, discard and retry from another peer. v2/btmh uses SHA-256 (BEP 52) — out of scope for v1 magnets.
- **Magnet URI**: `xt=urn:btih:` (40-hex or 32-base32) is the only mandatory param; `dn` advisory, `tr` repeatable, `x.pe=<host:port>` (repeatable direct peers) is in the current BEP 9 text; ignore unknown params gracefully.
- **Serving**: respond to requests with `data` only from validated, complete metadata ("peers that do not have the entire metadata MUST respond with a reject"); spec sanctions flood control (MAY reject after a served-bytes threshold); out-of-range piece → reject.
- **Integration hooks**: set bit in `HandshakeData.Create` (`src/Torrential/Peers/PeerPackets.cs:19`); check via `HandshakeResponse.Extensions`; dispatch id-20 messages in `PeerWireClient.ProcessAsync` (`src/Torrential/Peers/PeerWireClient.cs:310` default branch today).
