# Online cache and playlist verification

Date: 2026-12-14 (Asia/Shanghai). This batch is uncommitted and awaits the main integration build and separate commit.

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

Not run: real external source or weak-network playback; natural three-minute timeout; authenticated cover download; full WinUI favorites/playlist restart and navigation; BASS decoding of real non-WAV cache hits. No user settings or real logs were read. No player was launched and no audio was output. The final application build and product commits are owned by the main integration pass.

Tracked-diff credential-literal scan used three patterns over unstaged and staged tracked diffs and found 0/0/0 matches. The negative-control credentials in the harness are synthetic and deliberately fake.

### UI and scope review findings

- Favorites navigation may retain a stale `DataContext`: `ShellPage.xaml.cs` loads the navigation item's `DataContext` from `PlaylistLibrary.Favorites`, while the playlist-library load is asynchronous; the `HavePlaylistMessage` handler refreshes playlist children but not the favorites item. A newly created favorites object could be replaced by the object loaded from storage. Rebind the favorites item after library load and before invoking it.
- The favorites item explicitly assigns localized content with `"Shell_Favorites".GetLocalized()`, while both resource files define only `Shell_Favorites.Content`; `ResourceExtensions.GetLocalized()` calls `ResourceLoader.GetString(resourceKey)` verbatim and has no `.Content` fallback. That assignment therefore cannot return the translated label and can overwrite the XAML `x:Uid` label with an empty value or a resource lookup failure. Remove the redundant assignment and let `x:Uid` provide the content.
- `SettingsViewModel` exposes the normalization toggle, but `SettingsPage.xaml` has no binding to it. The EQ dialog does expose a normalization toggle; discoverability still needs a live UI check.
- The outside-click handler is attached to `XamlRoot.Content`, while `ContentDialog` is hosted in a popup. Static inspection cannot establish that clicks on the smoke layer route through that root. Confirm outside-click dismissal and the visible close button in the live app.
- `MiniPlayerWindow.xaml` and `RootPlayBarView.xaml` have no diff from HEAD. `MiniPlayerWindow.xaml.cs` still defines 372×110 DIP; the two-row content and three-column bottom row `*/Auto/Auto` are present. Static inspection does not prove the hover swap or two lyric lines visually.
- Search behavior was not changed.

### Follow-up read-only review of the current playback/gapless changes

- The main thread has addressed the pause/version mismatch identified during review: `Pause()` now updates `PlayRequestVersion` on both current and retired plans before awaiting the native pause. In the ordinary pause/resume path, a prepared handoff remains eligible for consumption.
- One remaining boundary needs a decision: `ConsumeGaplessTransitionAsync()` promotes the native stream before the UI callback validates that the `plan.Entry` still exists in the queue. If the preloaded entry was removed after the mix-time handoff but before UI consumption, `IndexOf` returns `-1` and the method leaves UI state on the previous song even though native playback has promoted the next stream. The native end callback has already returned after publishing the handoff, so normal manual advancement may not occur at that boundary. Preserve the promoted song in UI state even when its queue item was removed, with a safe queue index policy, or prevent removing the active pending entry once the handoff is committed.
- If UI validation rejects an already-consumed transition because the plan is missing, version is stale, player is disposing, or the entry index is negative, `_retiredGaplessPlan` is not cleared in that return path. It can retain a song/cover object until a later successful transition or disposal. This is a bounded reference, but should be cleared when the corresponding token has been definitively consumed or rejected.
- Replacing an existing retired plan when a newer plan is invalidated is safe only while the native layer guarantees there can be at most one armed handoff; current native state has one pending stream/token, which appears to provide that bound. This remains static inspection, not a concurrency stress result.

## ROLLBACK

This batch has not been committed. After integration, revert its eventual dedicated commit with `git revert <cache-playlists-commit>`. Do not restore whole shared files because the audio batches also edit adjacent files. The regression harness only writes under its ignored `bin/` and `obj/` output directories.
