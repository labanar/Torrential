# Spec 52: Add streaming support

[Feature #52](https://github.com/labanar/Torrential/issues/52) on `feature/52-add-streaming-support`

> **Pitch.** Streamable torrents. Build an extension to the Torrential core library that allows for a torrent to be streamed with an m3u8 playlist. Ideally we can intelligently select the biggest media file and find any subtitle files as well and make sure we pre-load those so we can stream with or without subs.

## Outcome

1. For a torrent's metadata, the streaming extension chooses the largest file with a known video extension as the main media file and, as subtitles, the sidecar `.srt`, `.vtt`, `.ass` and `.sub` files next to it. Samples, `.nfo` and other files are not chosen.
2. Preparing a stream sets the piece priority so subtitle files, the start of the main file and its tail download first, then sequentially from the start. A seek moves the sequential window to the seek point.
3. `GET /stream/{infoHash}/master.m3u8` returns a valid HLS master playlist whose media playlist and segments decode with ffmpeg. Video is copied; audio is converted to AAC only when the source audio is not AAC. A segment request whose pieces are still missing waits up to a timeout, then fails with a clear status.
4. When subtitles exist, the master playlist has an `EXT-X-MEDIA` `SUBTITLES` group with one track per subtitle file, each served as valid WebVTT, so playback works with or without subtitles.
5. Against a real torrent downloaded over loopback, the Web host's prepare, status, master playlist, segment and subtitle endpoints play the file end to end while it is still downloading.

Not in this Feature: a web UI player; video transcoding; extracting subtitle tracks embedded in the media container.

## How it works

A new project `src/Torrential.Extensions.Streaming` (like `Torrential.Extensions.Indexing`) exposes `AddTorrentialStreaming()` and `MapTorrentialStreamingEndpoints()`, wired in `Torrential.Web`. Torrents keep one `.part` file; `PartFileSegmentReadStream` reads file byte ranges from it, and `PieceSelector` picks pieces rarest-first under the `FileSelectionPieceMap` mask. The extension adds a sequential window to the piece selection (filling in the empty `SequentialPieceSelectionStrategy`) and ffmpeg reads the main file through a local feed of those bytes.

```mermaid
sequenceDiagram
    participant C as Player
    participant E as Streaming endpoints
    participant S as StreamingService
    participant P as PieceSelector
    participant F as ffmpeg
    C->>E: POST prepare
    E->>S: select main file + subtitles
    S->>P: window = subs, head, tail
    C->>E: GET master.m3u8
    E->>F: remux (copy video, AAC if needed)
    F-->>E: media playlist + segments
    E-->>C: master with SUBTITLES group
    C->>E: GET segment N
    E->>S: pieces present? (wait with timeout)
    S->>P: window follows the requested position
    E-->>C: segment
```

Endpoints: `POST /stream/{infoHash}/prepare`, `GET /stream/{infoHash}/status` (buffer ready, selected files), `GET /stream/{infoHash}/master.m3u8`, `GET /stream/{infoHash}/segments/{name}`, `GET /stream/{infoHash}/subtitles/{n}.vtt`. ffmpeg and ffprobe must be on the PATH, and the web image installs ffmpeg. Subtitle files convert to WebVTT with ffmpeg.

Terms added: **Main media file** (the file streamed), **Sequential window** (the range of pieces prioritised ahead of the playback position).

## Validation loop

**Running it**

Run from the repository root with the .NET 11 SDK. ffmpeg and ffprobe must be installed. Tests use local fixtures generated with ffmpeg, never the internet. Each Phase gives its own targeted `dotnet test --filter` command. The Web host runs with `dotnet run --project src/Torrential.Web` for the curl Checks.

**The agent proves** each Check by running it and keeping the Evidence. **The operator reviews** that Evidence and **tries** by curl, then `ffplay` or VLC, where each Phase says.

## Phases

### Phase 1: Project, file selection and piece window

Creates the streaming project, chooses the main media file and subtitles, and adds the sequential piece window with seek.

Depends on: nothing

Requires: `dotnet` 11

UI surface: none

**The agent proves:**

| Check | What is done | Passes when | Evidence | Proves |
| --- | --- | --- | --- | --- |
| 1.1 | Run `dotnet test test/Torrential.Tests --filter "FullyQualifiedName~Streaming.FileSelection"`, over a metadata fixture with many files, a sample, an nfo and two subtitle files. | The largest video is chosen as the main media file, the two sidecar subtitles are chosen, and the sample and nfo are not. | Test transcript showing the passing cases. | Outcome 1 |
| 1.2 | Run `dotnet test test/Torrential.Tests --filter "FullyQualifiedName~Streaming.PieceWindow"`. | The window order is subtitles, head, tail, then sequential from the head. After a seek, the window starts at the seek point. Pieces outside the selected files stay masked. | Test transcript with the asserted piece orders. | Outcome 2 |

**The operator reviews and tries:**

Review both test transcripts and the fixture file list.

1. Run the two commands above and confirm they pass.

### Phase 2: HLS playlist, subtitles and endpoints

Produces HLS with ffmpeg and exposes the prepare, status, master, segment and subtitle endpoints in the Web host.

Depends on: Phase 1

Requires: `dotnet` 11, `ffmpeg`, `ffprobe`, `curl`

UI surface: none

**The agent proves:**

| Check | What is done | Passes when | Evidence | Proves |
| --- | --- | --- | --- | --- |
| 2.1 | Run `dotnet test test/Torrential.Tests --filter "FullyQualifiedName~Streaming.Playlist"`. The test builds a small mkv (H.264 plus AC3 audio) with ffmpeg, writes it into a fake `.part` file, requests `master.m3u8` and a segment, then runs `ffprobe` and an ffmpeg decode on the output. | The master playlist parses, the segments decode without errors, video is copied and the audio stream is AAC. A request for pieces that never arrive returns a timeout status after the configured wait. | The saved playlists, the `ffprobe` output and the test transcript. | Outcome 3 |
| 2.2 | Run `dotnet test test/Torrential.Tests --filter "FullyQualifiedName~Streaming.Subtitles"`, with two sidecar subtitle files (`.srt` and `.ass`) beside the fixture video. | The master playlist has an `EXT-X-MEDIA:TYPE=SUBTITLES` entry per file. Each subtitle URL returns a file starting with `WEBVTT` that ffmpeg parses. A video with no subtitles has no SUBTITLES group. | The master playlist and the `.vtt` files. | Outcome 4 |

**The operator reviews and tries:**

Review the saved playlists, the `ffprobe` output and the `.vtt` files.

1. Run the two commands above.
2. Start the Web host, add a torrent with a video, call `POST /stream/{infoHash}/prepare`, then `curl` the `master.m3u8` URL and open it in `ffplay` or VLC.

### Phase 3: End to end over loopback

Proves the whole path against a real torrent: a loopback seeder and the Web host streaming a file while it downloads.

Depends on: Phase 1, Phase 2

Requires: `dotnet` 11, `ffmpeg`, `ffprobe`, `curl`

UI surface: none

**The agent proves:**

| Check | What is done | Passes when | Evidence | Proves |
| --- | --- | --- | --- | --- |
| 3.1 | Build a loopback seeder if none exists, with a torrent of a generated mkv plus a `.srt`. Start the seeder and the Web host with `dotnet run --project src/Torrential.Web`. Add the torrent, then run `curl -X POST` on `prepare`, poll `status`, `curl` `master.m3u8`, and run `ffprobe` on the master URL. Then fetch a segment far into the file. | `status` reports the buffer ready before the download completes. `ffprobe` reads the video and audio streams and lists a subtitle track. The far segment is served after the window jumps to it. The torrent completes with all pieces verified. | The Web host log, the curl transcript, the saved playlists and the `ffprobe` output. | Outcome 5 |

**The operator reviews and tries:**

Review the log, the transcript and the `ffprobe` output.

1. Start the host as Check 3.1 does and add a torrent.
2. Run `curl http://localhost:<port>/stream/<hash>/master.m3u8`, then play the URL in `ffplay` or VLC, with and without the subtitle track.

## Decisions

| Record | Decision |
| --- | --- |
| [ADR 52.1](../adr/52-1-streaming-as-ffmpeg-extension.md) | Streaming is a separate extension that shells out to ffmpeg |

Issue: [#52](https://github.com/labanar/Torrential/issues/52)
