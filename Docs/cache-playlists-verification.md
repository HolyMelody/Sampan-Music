# Online cache and playlist verification

Date: 2026-12-14 (Asia/Shanghai). Delivered in commit `4dd44d23532eacbc8991d7f3db34834d4c64489d`.

## MODIFIED

- `UntamedMusicPlayer/Services/OnlinePlaybackCache.cs`: cache identity is provider slot, stable song ID, and quality, independent of expiring stream URLs. Missing IDs are skipped. Content-Type selects `.mp3`, `.flac`, `.wav`, `.ogg`, or `.aac`; unknown types use `.audio`. Lookup enumerates completed files by stable key and removes duplicate extensions. A partial HTTP 206 response is rejected. Oversized Content-Length is rejected early and the streaming limit remains 2 GiB. Cancellation removes the `.part` file. Cache filesystem errors stay out of the playback path.
- `UntamedMusicPlayer/Models/PlaylistInfo.cs`: all playlist insertion paths create durable online song copies. Copies preserve the favorites marker. Adding an online song does not resolve its play URL just to build a playlist cover; credential-bearing cover URLs do not enter `CoverPaths`.
- `UntamedMusicPlayer/Models/PlaylistLibrary.cs`: favorites toggles are serialized across asynchronous cover/database work so rapid taps cannot add duplicates.
- `UntamedMusicPlayer/OnlineAPIs/CloudMusicAPI/Models/CloudOnlineSongInfo.cs`: durable online items retain source/song identity and clear transient play URLs. Subsonic cover persistence stores only `subsonic-cover:<opaque-id>`, accepting 1–512 ASCII alphanumeric, `.`, `_`, `~`, `:`, or `-` characters and validating the reference again when copied. Playback rebuilds an artwork URL with the current source configuration. `LoadCoverAsync` returns false when the window/dispatcher is missing or dispatch rejects the callback.
- `UntamedMusicPlayer/OnlineAPIs/Aggregator/AggregatorClient.cs`: adds a small wrapper over the existing Subsonic URL builder to reconstruct the current artwork URL. Search behavior, sorting, and result counts were not changed.
- `tests/cache-regression/`: isolated reproducible harness; build-time source extraction changes only the production cache root and compiles the production brief cloud song and cover URL builder. Generated `bin/` and `obj/` are ignored. `results.json` preserves the last run.

## DIFF

Online cache entries become visible only after a complete response has been validated and the temporary file has been closed. Stable identity allows a changed signed URL to hit the prior cache entry. Persistent favorites contain stable provider identity without play URL, credentials, or signed artwork URL; supported Subsonic artwork can be reconstructed after restart from its opaque cover ID and the current local source configuration.

## VERIFICATION

Reproduce from the repository root:

```powershell
& 'C:/Users/xyh/.dotnet11/sdk/dotnet.exe' run --project 'tests/cache-regression/cache-regression.csproj' -c Release --no-restore
```

Final run exited 0 with **21/21 passing**. Results are in [`tests/cache-regression/results.json`](../tests/cache-regression/results.json). The source cache SHA256 at that run was `6ED0C44D413905778095B8795C2D8E75EA44431C7D95309D346339AD605E454F`.

The harness uses an ephemeral localhost TCP HTTP server, synthetic media, an isolated cache root, and a sparse NTFS file for the capacity boundary. It made 24 concurrent requests for one key and observed one request; the 96,044 byte WAV matched byte-for-byte and BASS opened the completed `.wav` cache hit as a decode-only stream with output device 0. The harness did not play audio or initialize an output endpoint. The 2 GiB eviction case used the sparse file's logical size rather than physically writing 2 GiB.

MemoryPack 1.21.4 serialized the real production brief-song class. A synthetic transient object containing a deliberately fake credential was detected by the negative control. Its durable copy retained source slot, stable song ID, and the opaque cover ID, cleared the play URL, and contained no credential. The production Subsonic URL builder used a different synthetic current credential and restored the cover ID without retaining the old credential. Encoded hostile IDs and forged opaque references were rejected while song identity remained intact.

Other passing cases covered quality separation; same ID with a changed URL and zero new requests; `.mp3`, `.flac`, `.ogg`, `.aac`, and unknown Content-Type suffix selection; stale duplicate-extension cleanup; HTTP 503, HTML, Content-Length truncation, and HTTP 206 rejection; slow-body cancellation and recovery; missing identity; and LRU eviction. Non-WAV suffix selection was verified; non-WAV decoding was not.

Key raw output from the final run (7 lines, below the 40-line limit):

```text
{"test":"production-memorypack-persistent-song-roundtrip","pass":true,"detail":{"fakeCredentialNegativeControlDetected":true,"durableContainsCredential":false,"SourceSlot":4,"AggregatorSongId":"subsonic|stable-song-17","coverReference":"subsonic-cover:opaque-cover-42","pathEmpty":true,"bytes":157}}
{"test":"hostile-cover-id-does-not-persist-query-secret","pass":true,"detail":{"coverReferenceOmitted":true,"songIdentityPreserved":true,"pathEmpty":true}}
{"test":"forged-opaque-reference-revalidated","pass":true,"detail":{"unsafeReferenceOmitted":true,"songIdentityPreserved":true}}
{"test":"production-cover-url-current-credentials","pass":true,"detail":{"currentCredentialUsed":true,"oldCredentialAbsent":true,"opaqueCoverRestored":true}}
{"test":"complete-concurrent-dedup-and-bass-decode-open","pass":true,"detail":{"requests":1,"complete":true,"hit":true,"extension":".wav","bassInitialized":true,"bassLoadsCacheHit":true,"bytes":96044,"noPlayback":true}}
{"test":"partial-not-cached","pass":true,"detail":{"requests":1,"partialFiles":0}}
{"test":"cancel-slow-incomplete","pass":true,"detail":{"stopped":true,"cancelMilliseconds":11.1694,"partialFiles":0}}
```

Not run: real external source or weak-network playback; natural three-minute timeout; authenticated cover download; full WinUI favorites/playlist restart and navigation; BASS decoding of real non-WAV cache hits. Full application build and the EQ controls/outside-click UI checks are recorded in the delivery report. No user settings or real logs were read by this isolated harness.

Tracked-diff credential-literal scan used three patterns over unstaged and staged tracked diffs and found 0/0/0 matches. The negative-control credentials in the harness are synthetic and deliberately fake.

### UI and scope review findings

- Favorites navigation is rebound from `Data.PlaylistLibrary.Favorites` in the `HavePlaylistMessage` handler after playlist-library loading.
- The redundant localization assignment was removed; the favorites label uses the `Shell_Favorites` XAML `x:Uid` resources.
- The normalization toggle is available in the EQ dialog. Live UIA/screenshot verification confirmed the EQ and normalization controls, the visible close button, and outside-click dismissal.
- `MiniPlayerWindow.xaml` and `RootPlayBarView.xaml` have no diff from HEAD. `MiniPlayerWindow.xaml.cs` still defines 372×110 DIP; the two-row content and three-column bottom row `*/Auto/Auto` are present. Static inspection does not prove the hover swap or two lyric lines visually.
- Search behavior was not changed.

### Follow-up read-only review of the current playback/gapless changes

- The main thread has addressed the pause/version mismatch identified during review: `Pause()` now updates `PlayRequestVersion` on both current and retired plans before awaiting the native pause. In the ordinary pause/resume path, a prepared handoff remains eligible for consumption.
- The removed-entry boundary has a recovery path: when native audio has promoted the stream but its queue entry disappeared before UI reconciliation, `ConsumeGaplessTransitionAsync()` still updates current song and SMTC state and clamps the queue index to a valid neighboring position. This narrow interleaving remains statically reviewed rather than reproduced in live playback.
- Consumed or rejected transition tokens clear the matching retired plan, avoiding retention of stale song and cover references.
- Replacing an existing retired plan when a newer plan is invalidated is safe only while the native layer guarantees there can be at most one armed handoff; current native state has one pending stream/token, which appears to provide that bound. This remains static inspection, not a concurrency stress result.

## ROLLBACK

This batch is committed as `4dd44d23532eacbc8991d7f3db34834d4c64489d`. Roll it back with `git revert 4dd44d23532eacbc8991d7f3db34834d4c64489d`. Do not restore whole shared files because adjacent commits also edit shared files. The regression harness only writes under its ignored `bin/` and `obj/` output directories.
