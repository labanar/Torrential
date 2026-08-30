# Metadata fetch failure policy

Type: grilling
Status: resolved

## Question

What happens when a magnet's metadata cannot be fetched — and what does the user see?

Scenarios to settle with the user:

- All `tr=` trackers unreachable or announce returns zero peers.
- Peers connect but none support ut_metadata, or all reject/stall the requests.
- Does the engine retry forever (qBittorrent-style, torrent sits in awaiting-metadata indefinitely), or give up after a timeout and mark the torrent errored?
- How is the failure surfaced in the UI (status text, error badge, toast on add)? Is delete the only exit, or is there a "retry now" affordance?
- Immediate-add validation: which failures are caught synchronously at add time (malformed URI, v2-only magnet, no trackers present) versus asynchronously?

Resolve via grilling + domain-modeling; the outcome feeds the engine flow in [Magnet add engine flow](07-magnet-add-engine-flow.md).

## Answer

Grilled 2026-08-29.

- **Synchronous rejection at add time** — the add fails with a distinct, human-readable error and nothing enters the list for: (1) malformed URI / not a magnet, (2) v2-only magnet (no `btih`), (3) no peer sources — no `tr=` trackers (and no `x.pe=` direct peers, if [Magnet add engine flow](07-magnet-add-engine-flow.md) opts to honor those). Rationale: with trackers-only discovery a source-less magnet can never resolve, so accepting it parks a permanently stuck row.
- **Asynchronous failures: retry indefinitely.** No timeout, no error state. The pending torrent re-announces on the trackers' normal cadence and retries metadata requests against peers with backoff until it succeeds or the user deletes it. Cadence/backoff numbers and per-torrent peer-request concurrency are implementation details owned by [ut_metadata: requesting side](05-ut-metadata-requesting.md) and [Magnet add engine flow](07-magnet-add-engine-flow.md).
- **Controls are uniform**: start/stop/delete apply to an awaiting-metadata torrent exactly as to a normal one — stop halts announcing and metadata requests, start resumes, delete removes the pending magnet.
- **Surfacing the wait**: the torrent row shows the awaiting-metadata status (canonical term owned by [Metadata-less torrent representation](03-metadata-less-torrent-representation.md)) plus connected peer count; the detail pane's tracker view shows announce results/errors exactly as for normal torrents. No "no peers yet" badge for now — can be layered on later if this proves insufficient.
