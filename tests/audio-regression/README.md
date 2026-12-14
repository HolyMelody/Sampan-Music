# Audio playback regression

Standalone Windows x64 harness. Requires .NET 11 SDK and the built product native libraries.
Run from repository root; outputs should be outside the checkout (recordings are not checked in).
Stop the player first: a paused exclusive endpoint can still cause BASS_ERROR_BUSY (46).

```powershell
$dotnet = 'C:/Users/xyh/.dotnet11/sdk/dotnet.exe'
$project = './tests/audio-regression/audio-regression.csproj'
$libs = (Resolve-Path './UntamedMusicPlayer/Libraries/x64').Path
& $dotnet build $project -c Release -v:q
& $dotnet run --project $project -c Release --no-build -- $libs 'D:/Melody/tools/audio-regression/repro-lifecycle'
& $dotnet run --project $project -c Release --no-build -- $libs 'D:/Melody/tools/audio-regression/repro-control' loopback shared control
& $dotnet run --project $project -c Release --no-build -- $libs 'D:/Melody/tools/audio-regression/repro-known-gap' loopback shared control-gap
& $dotnet run --project $project -c Release --no-build -- $libs 'D:/Melody/tools/audio-regression/repro-shared' loopback shared queue
& $dotnet run --project $project -c Release --no-build -- $libs 'D:/Melody/tools/audio-regression/repro-exclusive' loopback exclusive queue
```

The standard run synthesizes 2 s PCM WAV tracks and checks shared/exclusive tempo topology,
seek, sequential preload/promote, final end callback, and ten cancel cycles per mode.
`schedulePcmGapMs` is native scheduling data, never a measured acoustic/output gap.

The three loopback scenarios separate fixture/capture bias from queue behavior:

- `control`: one 4 s WAV containing 440 Hz followed immediately by 880 Hz; no queue promotion.
- `control-gap`: same single WAV with an exact 53 ms zero region between tones.
- `queue`: two 2 s WAVs joined through the product preload/queue exports.

Loopback records WASAPI device-frame and QPC positions and packet flags in `capture-packets.json`.
Missing device frames are zero padded instead of silently concatenated. Global capture validity
and the local 1.7–2.35 s boundary window are reported separately. Any affected window with
missing/overlapping frames, discontinuity, or timestamp errors is invalid for acceptance.
The initial packet's discontinuity is expected and excluded from the global count.
The capture thread is joined before the WAV closes.

Keep WAV, JSON report, packet ledger, and tone-windows together. Both frequencies must be
captured before any continuity conclusion. WASAPI exclusive streams are usually invisible
to system loopback: no samples/two tones means NOT RUN, never PASS. Exit 0 verifies lifecycle
commands, not acoustic acceptance; inspect the report explicitly.

Silence means complete 1 ms RMS windows below -50 dBFS. Output DSP can ring into a known
silence region: on Realtek the 53 ms fixture produced only 43 ms below threshold. Thus 0 ms
quiet means no detected quiet interval at this threshold/resolution; it does not prove an
exact mathematical zero gap. Frequency projection uses 25 ms windows and 1 ms hops. The
midpoint of last dominant 440 and first dominant 880 is a handoff estimate only for contiguous
tones; for a known gap it falls near the middle of the gap. Compare `control` and `queue`,
and do not interpret midpoint offset as silence duration.

The native consume notification is a mix-time event and can precede audible playback by
render-buffer latency. Its UTC timestamp cannot serve as the physical handoff timestamp.
The 15 s idle CPU result covers this standalone harness, not full WinUI performance.
