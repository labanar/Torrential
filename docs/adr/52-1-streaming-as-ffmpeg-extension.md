# ADR 52.1: Streaming is a separate extension that shells out to ffmpeg

Streaming lives in a new `Torrential.Extensions.Streaming` project, beside the SignalR and Indexing extensions, and produces HLS by remuxing the downloading file with ffmpeg.

Rejected: byte-range playlists without ffmpeg, which only work for already-fragmented MP4 and fail on most MKV and MP4 torrents. Also rejected: building streaming into the core engine, which would force the ffmpeg dependency on every consumer of the library.

Spec: [52-add-streaming-support](../specs/52-add-streaming-support.md)
