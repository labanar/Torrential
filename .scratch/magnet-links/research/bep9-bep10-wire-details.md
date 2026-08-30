# BEP 10 (Extension Protocol) + BEP 9 (ut_metadata / Magnet URIs): Wire-Level Requirements

Primary sources (fetched 2026-08-29):

- BEP 9 — Extension for Peers to Send Metadata Files: <https://www.bittorrent.org/beps/bep_0009.html>
- BEP 10 — Extension Protocol: <https://www.bittorrent.org/beps/bep_0010.html>
- BEP 3 — The BitTorrent Protocol Specification: <https://www.bittorrent.org/beps/bep_0003.html>
- BEP 52 — BitTorrent v2 (validation context only): <https://www.bittorrent.org/beps/bep_0052.html>

Claims are cited to the BEP and (where the spec has them) its section names. Anything the specs do not say is explicitly labeled **common practice**.

---

## 1. Handshake advertisement (reserved bit)

The standard BitTorrent handshake (BEP 3, "peer protocol") is 68 bytes:

| offset | len | content |
|-------:|----:|---------|
| 0      | 1   | `19` (0x13), length of protocol string |
| 1      | 19  | `"BitTorrent protocol"` |
| 20     | 8   | reserved bytes — per BEP 3, "eight reserved bytes, which are all zero in all current implementations" |
| 28     | 20  | info_hash |
| 48     | 20  | peer_id |

BEP 10 ("handshake" / advertisement) claims one bit of the 64-bit reserved field. The spec's exact wording: support is signaled by setting the **"bit 20 from the right"** (counting starts at 0) of the reserved field, and it gives the concrete test expression:

> "(reserved_byte[5] & 0x10) is the expression to use for checking if the client supports extended messaging." — BEP 10

So: reserved byte index 5 (0-based, i.e., handshake byte offset 20+5 = **25**), mask **0x10**.

Requirements for an implementation:

- **When sending** a handshake (both inbound-reply and outbound-initiate), set `reserved[5] |= 0x10`.
- **When receiving**, test `reserved[5] & 0x10` on the peer's handshake. A client **must not send any extended (id 20) messages** to a peer that did not advertise the bit; extended messaging is only in effect when **both** sides set it (BEP 10: the extension handshake "should be sent immediately after the standard bittorrent handshake to any peer that supports this extension protocol").

## 2. Extended handshake (BEP 10)

### Message framing

All BEP 10 traffic rides on a single new BitTorrent peer-wire message, **message id 20** (BEP 10, "extension message" — id 20 was chosen "to avoid clashing with the "Fast extension"" ids). Layout (all integers big-endian, as everywhere in the peer wire protocol):

```
uint32  length_prefix        // big-endian; counts everything after itself
uint8   bt_message_id = 20   // "extended" message
uint8   extended_message_id  // 0 = handshake; >0 = extension message as negotiated
bytes   payload              // for the handshake: a bencoded dictionary
```

`length_prefix = 2 + len(payload)`.

### Handshake payload (extended message id 0)

The payload is a bencoded dictionary. Keys per BEP 10:

- **`m`** — "Dictionary of supported extension messages which maps names of extensions to an extended message ID for each extension message." (BEP 10.) The IDs are **locally chosen** by the sender. Example (BEP 10 gives `{"m": {"ut_pex": 1}, "v": "µTorrent 1.2"}`, which encodes as):

  ```
  d1:md6:ut_pexi1ee1:v14:µTorrent 1.2e
  ```

- **`p`** — local TCP listen port (integer). Optional.
- **`v`** — client name and version, UTF-8 string. Optional.
- **`yourip`** — compact representation of the IP address this peer sees you as: 4 bytes (IPv4) or 16 bytes (IPv6), as a bencoded string. Optional.
- **`ipv6`** / **`ipv4`** — sender's own IPv6 (16 bytes) / IPv4 (4 bytes) compact address strings. Optional.
- **`reqq`** — integer: number of outstanding request messages this client supports without dropping any. Optional.
- Extension specs may add top-level keys here too — BEP 9 adds **`metadata_size`** (see §3).

Per BEP 10, "Any unknown names should be ignored by the client" — both unknown `m` entries and unknown handshake keys. Do not disconnect over them.

### ID negotiation semantics (critical)

- BEP 10: "The extension message IDs are the IDs used to send the extension messages **to the peer sending this handshake**. i.e. The IDs are local to this particular peer." Concretely: when you send `ut_metadata` messages to a peer, the `extended_message_id` byte you write is the id **the peer** listed for `ut_metadata` in **its** `m` dict. Messages arriving at you use the id **you** advertised in **your** `m` dict. The two directions are independent; the numbers usually differ.
- **Id 0 in `m` means disabled**: BEP 10 — "setting an extension number to zero means that the extension is not supported/disabled."
- **Timing**: the extended handshake "should be sent immediately after the standard bittorrent handshake" (BEP 10). Common practice: send it before/alongside `bitfield`.
- **Re-sending**: BEP 10 allows sending the handshake multiple times to enable/disable extensions ("the sending client should not be disconnected"); a subsequent handshake dictionary need only carry the *changes* to `m` (additive/actualized model — entries can be added, or zeroed to disable).

## 3. ut_metadata messages (BEP 9)

### Advertising (BEP 9, "extension header")

A client supporting metadata exchange adds `"ut_metadata"` to its `m` dict, and — when it **has** the metadata — a top-level integer **`metadata_size`** giving the size in bytes of the info-dictionary. BEP 9's example handshake:

```
{'m': {'ut_metadata', 3}, 'metadata_size': 31235}
```

(i.e., name `ut_metadata` mapped to locally-chosen id 3; bencoded: `d1:md11:ut_metadatai3ee13:metadata_sizei31235ee`).

### What "metadata" is (BEP 9, "metadata")

The metadata is the **info-dictionary section of the .torrent file only** (the exact bencoded bytes whose SHA-1 is the info-hash — see §4). It "is handled in blocks of 16KiB (16384 Bytes)", indexed starting at 0; "All blocks are 16KiB except the last block which may be smaller." (BEP 9.) So:

```
piece_count = ceil(metadata_size / 16384)
piece i size = 16384 for i < piece_count-1; metadata_size - 16384*(piece_count-1) for the last
```

### The three messages (BEP 9, "extension message")

Each is an extended message (framing from §2) whose payload starts with a bencoded dictionary containing at least `msg_type` and `piece`:

| msg_type | name | extra keys | example bencoding |
|---:|---|---|---|
| 0 | request | none | `d8:msg_typei0e5:piecei0ee` — `{'msg_type': 0, 'piece': 0}` |
| 1 | data | `total_size` (int) | `d8:msg_typei1e5:piecei0e10:total_sizei3425ee` + raw piece bytes |
| 2 | reject | none | `d8:msg_typei2e5:piecei0ee` — `{'msg_type': 2, 'piece': 0}` |

**`data` message payload layout** — the piece bytes come **after** the bencoded dict, *not inside it*: per BEP 9, the metadata piece "is not a part of the dictionary" but "is a part of the message (the length prefix MUST include it)". Byte layout of the full wire message:

```
uint32  length_prefix                 // 2 + len(bencoded_dict) + len(piece_bytes)
uint8   20
uint8   <peer's ut_metadata id>
bytes   d8:msg_typei1e5:piecei0e10:total_sizei31235ee   // bencoded header dict
bytes   <raw metadata piece bytes>                       // 16384 bytes, or less for last piece
```

**Parsing consequence**: there is no explicit length field for the dict, so the receiver must run a bencode parser over the payload, find the byte offset where the dictionary's terminating `e` ends, and treat everything after that offset as the raw piece. (The dict is small; common practice is to parse it and record consumed length.) Piece-size rule: "If the piece is the last piece of the metadata, it may be less than 16kiB. If it is not the last piece of the metadata, it MUST be 16kiB." (BEP 9.)

**`total_size`** in `data` messages is the full size in bytes of the entire metadata (same meaning as `metadata_size` in the handshake) — it lets a requester that learned of the extension without a usable `metadata_size` size its buffer. Common practice: if `total_size` conflicts with the `metadata_size` you already trusted, ignore/disconnect rather than resize mid-download.

### Edge cases

- **`ut_metadata` in `m` but no `metadata_size`**: the peer supports the extension but (typically) doesn't have the metadata yet — you cannot size the piece space, so you cannot request. Common practice: treat as unable to serve for now; you may still *serve* them, and a re-sent extended handshake from them later may add `metadata_size`.
- **`metadata_size` = 0 or negative**: invalid (there is no zero-byte info dict); common practice is to ignore the advertisement.
- **Absurdly large `metadata_size`**: the spec sets no ceiling; common practice is a sanity cap (widely-used clients cap around a few MiB, e.g. libtorrent historically ~4 MiB) to avoid memory abuse. Label: **common practice**, not spec.
- **Requests while incomplete**: see §6 — a peer without complete metadata MUST reject.

## 4. Validation of assembled metadata

- BEP 3 ("trackers" section) defines the v1 info-hash as "The 20 byte sha1 hash of the bencoded form of the info value from the metainfo file", and warns that "The info-hash must be the hash of the encoded form as found in the .torrent file … clients must either reject invalid metainfo files or extract the substring directly. They must not perform a decode-encode roundtrip on invalid data." For BEP 9 this means: hash the **exact received bytes** (concatenated pieces), and when later serving, serve the exact bytes you validated — never re-encode.
- BEP 9 requires the serving side to guarantee integrity: peers "MUST verify that any piece it sends passes the info-hash verification", i.e., only serve pieces of a metadata blob whose SHA-1 equals the torrent's info-hash.
- **Requester procedure** (spec-implied + common practice): after receiving all `ceil(metadata_size/16384)` pieces, compute SHA-1 over the concatenation; if it equals the magnet's btih info-hash, bdecode it as the info dict and proceed. On mismatch, discard the whole blob; **common practice** is to mark/disconnect the peer(s) that supplied the bad data and retry the download from a different peer (per-peer attribution is imperfect when pieces came from several peers — some clients restart requesting all pieces from a single peer).
- **v2 note (BEP 52)**: "For meta version 2 SHA2-256 is used" for the info-hash, and "For some uses as torrent identifier it is truncated to 20 bytes." BEP 9's v2 magnet form carries it as `xt=urn:btmh:<multihash-formatted hex of the full 32-byte hash>`. A v1/btih magnet implementation validates with SHA-1 only; if you ever accept `btmh`, validation must use SHA-256 of the (v2) info dict instead. BEP 52 does not change the ut_metadata message mechanics.

## 5. Magnet URI format (BEP 9, "magnet URI format")

BEP 9 defines:

```
v1: magnet:?xt=urn:btih:<info-hash>&dn=<name>&tr=<tracker-url>&x.pe=<peer-address>
v2: magnet:?xt=urn:btmh:<tagged-info-hash>&dn=<name>&tr=<tracker-url>&x.pe=<peer-address>
```

- **`xt`** — the only **mandatory** parameter ("xt is the only mandatory parameter" — BEP 9). For v1/btih the info-hash is "hex-encoded" (40 chars) "for compatibility with existing links … clients should also support the 32 character base32 encoded infohash" (BEP 9 wording to this effect; accept both, case-insensitively). For v2/btmh it is the multihash-formatted, hex-encoded full (32-byte SHA-256) info-hash.
- **`dn`** — optional display name, advisory only: "may be used by the client to display while waiting for metadata" (BEP 9). Never use it for validation.
- **`tr`** — optional tracker URL; **may be repeated** for multiple trackers; values are URL-encoded. If no `tr` is present, "the client SHOULD use the DHT (BEP 0005) to acquire peers" (BEP 9).
- **`x.pe`** — **yes, BEP 9's magnet section defines it** (it was added to the spec later; the current spec text includes it): a direct peer address of the form `hostname:port`, `ipv4:port`, or `[ipv6]:port`, and it may appear multiple times. Use these as bootstrap peers to dial directly.
- **Unknown parameters** (`ws=`, `xs=`, `so=`, `as=`, etc., from other specs/conventions): BEP 9 does not define them; **common practice** (and general URI robustness) is to ignore unrecognized parameters gracefully — never treat them as fatal.

## 6. Serving side (responder behavior)

Per BEP 9:

- Answer a `request` for a valid piece index with a `data` message containing that piece (16 KiB, or the smaller final piece) plus `total_size`, and only from metadata that "passes the info-hash verification" (BEP 9 — MUST).
- **Incomplete metadata**: "Peers that do not have the entire metadata MUST respond with a reject message to any metadata request." (BEP 9.) So during your own magnet bootstrap, reject everything until your copy is complete and validated.
- **Flood control**: the spec explicitly sanctions it — clients "MAY" reject request messages "after a certain number of them have been served" (BEP 9; the spec frames this as protection against peers requesting excessive amounts, suggesting the served-data threshold be tied to a small multiple of the metadata size — e.g., a copy of the metadata per peer is plenty). Rejecting is done with msg_type 2 echoing the requested `piece`.
- **Out-of-range piece index** (>= ceil(metadata_size/16384), or negative): the spec does not enumerate this case explicitly; **common practice** is to answer with `reject` (never `data`), optionally dropping peers that persist.
- Do not advertise `metadata_size` in your extended handshake until you actually hold validated metadata; you may re-send the extended handshake later to add it (BEP 10 re-handshake, §2).

## 7. Local integration points (Torrential)

File: `C:\Users\Rami\source\repos\Torrential\src\Torrential\Peers\HandshakeService.cs`

- **Sending reserved bytes**: `Writehandshake` (HandshakeService.cs:102-113) builds the 68-byte handshake via `HandshakeData.Create` in `C:\Users\Rami\source\repos\Torrential\src\Torrential\Peers\PeerPackets.cs:14-25`, where line 19 — `data.Slice(20, 8).Clear();` — zeroes all 8 reserved bytes. **BEP 10 hook**: after the `Clear()`, set `data[25] |= 0x10` (reserved byte index 5). Note there is a near-duplicate `HandshakeData` in `src\Torrential.Core\Peers\PeerPackets.cs:13` that would need the same change if used.
- **Reading reserved bytes**: `ParseHandshake` (HandshakeService.cs:151-155) calls `TryReadPeerExtensions`, defined in `C:\Users\Rami\source\repos\Torrential\src\Torrential\Utilities\SequenceReaderExtensions.cs:38-47`, which reads the 8 reserved bytes as a big-endian `long` into `PeerExtensions` (`src\Torrential\Peers\PeerExtensions.cs` — a record struct of bytes `B1..B8`; reserved byte index 5 is `B6`). The result is stored on `HandshakeResponse.Extensions` (HandshakeService.cs:170, 180) but nothing currently inspects it — a `SupportsExtensionProtocol => (B6 & 0x10) != 0` property on `PeerExtensions` is the natural check.
- **Message dispatch**: `PeerWireClient.ProcessAsync` (`C:\Users\Rami\source\repos\Torrential\src\Torrential\Peers\PeerWireClient.cs:263-318`) switches on `(PeerWireMessageId)messageId`; extended messages (id 20) currently fall into the `default` "Unhandled message type" branch (line 310-313). A `case (PeerWireMessageId)20` (or new enum member `Extended = 20`) reading the first payload byte as the extended message id is where BEP 10 dispatch belongs.
