# E2E magnet flow coverage

Type: task
Status: claimed
Blocked by: 09

## Question

Add E2E coverage for the magnet add flow: paste a magnet in the web UI, the torrent appears as fetching metadata, metadata arrives over the wire, and the torrent fills in and starts downloading. Decide how the test simulates a metadata-serving peer — candidates: an in-process fake peer speaking the real TCP peer wire assembled from the existing pieces (`UtMetadataServer`, the `UtMetadata` codec, and the pipes harness pattern in `test/Torrential.Tests/PeerWireClientExtensionTests.cs`), or a second Torrential instance — plus a way to hand the engine that peer's address (tracker stub, or `x.pe=` direct-peer params if [Magnet add engine flow](07-magnet-add-engine-flow.md) opts to honor them). Cover at least the happy path and the visible fetching-metadata state; engine-level failure paths are already unit-covered by [ut_metadata: requesting side](05-ut-metadata-requesting.md) and [ut_metadata: serving side](06-ut-metadata-serving.md).
