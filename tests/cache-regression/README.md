# Online cache regression

This standalone Windows harness uses `TcpListener` on an ephemeral loopback port. It exercises the production cache with real HTTP responses and file operations, without opening the player or using user credentials. A build target runs `Prepare.ps1`, copying `OnlinePlaybackCache.cs` with **only** its root declaration changed to an isolated directory under this harness's `bin` output. It also extracts the complete production `BriefCloudOnlineSongInfo` class and cover URL methods, then compiles them with MemoryPack 1.21.4. Logger and WinUI stubs replace unrelated UI dependencies.

```powershell
& C:/Users/xyh/.dotnet11/sdk/dotnet.exe run --project ./tests/cache-regression/cache-regression.csproj -c Release
```

The result is `bin/Release/net11.0-windows/results.json`. The 2 GiB eviction fixture is an NTFS sparse file; the cache still observes its full logical size and applies the production 2 GiB limit. Tests cover 24 concurrent requests, byte-for-byte full WAV download, stable ID with changed URL, quality isolation, HTTP 503, HTML, truncated content, slow-body cancellation, recovery, missing identity, and LRU eviction. BASS opens the completed `.wav` cache path as a decode-only stream; the harness never calls play and never opens an output device. Content is synthetic; real online playback, credential/source reconfiguration, restart UI navigation, and external weak networks are not covered.

Production SHA256 is emitted during preparation to identify the tested cache source. Generated files live under `obj/production` and must never be copied back into the application. The MemoryPack roundtrip includes a deliberate fake credential in the transient song as a negative control, checks that the persisted copy contains no such credential, preserves source/song identity and opaque cover reference, then reconstructs a cover URL using a different fake current credential. No real source or credentials are used.
