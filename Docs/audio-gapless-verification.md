# Batch B: queued playback and measured boundary continuity

Date: 2026-12-14, Asia/Shanghai. Gapless and loudness share one native engine source and were integrated in commit `b035b7a45d6ef6ff4314c992462fd719449660eb`.

## MODIFIED

- `BassAudioEngine/bass_audio_engine.cpp` and exports: persistent queued mixer, preload generations, transition consumption and cancellation; shared/exclusive output retains its device pipeline.
- `UntamedMusicPlayer/Playback/AudioEngine.Gapless.cs`, `MusicPlayer.Gapless.cs`, playback integration and native declarations: prepare the next song off the playback command thread, reject obsolete metadata work, keep metadata for a transition already mixed before cancellation, and apply the configured album boundary delay.
- `tests/audio-regression`: reproducible native lifecycle, timestamped WASAPI loopback, single-file contiguous control and known 53 ms gap control.

## DIFF

At normal speed the source remains a decode stream without tempo DSP. Both output modes use one queued mixer for adjacent tracks. Failed preloads fall back to the ordinary next-song path. Preload generations stop work admitted by an obsolete queue; the managed epoch rejects obsolete metadata completion. Retired metadata is retained because native cancellation cannot retract audio already mixed into the render buffer.

The measurement tool now retains device-frame positions, QPC timestamps and packet flags, pads missing frames instead of joining separated packets, and joins the capture thread before closing the WAV. The previous DataAvailable-only capture discarded those timestamps and closed its writer immediately after an asynchronous stop request. Consequently its -109 ms / -29 ms frequency offsets cannot distinguish capture loss from product timing. They are not evidence of a confirmed 109 ms truncation defect. The older 53 ms quiet recording used a different native revision and run.

## VERIFICATION

Instrument: Windows WASAPI system loopback on the default Realtek render endpoint, 48 kHz stereo float32. Fixtures: two separate 48 kHz stereo PCM16 WAVs, each exactly 96,000 frames / 2 seconds, first nonzero frame 1 (0.020833 ms). Playback gain: 0.5. Silence: full 1 ms RMS windows below -50 dBFS. Frequency estimates: 25 ms rectangular projection windows, 1 ms hop. The handoff timestamp comes from recorded samples; native consume UTC is not used as the physical boundary.

Raw artifact directory names below identify retained WAV, JSON report, packet ledger and frequency-window series outside the checkout. Recordings are not committed.

| Run | Local missing frames / discontinuities | Quiet at boundary | Frequency midpoint offset | Interpretation |
|---|---:|---:|---:|---|
| `queue-timestamped` | 0 / 0 in 1.772–2.273 s | 0 ms | +2 ms | Local boundary accepted |
| `queue-timestamped-repeat1` | 0 / 0 in 1.7–2.35 s, 65 packets | 0 ms | +4 ms | Local boundary accepted |
| `queue-timestamped-clean1` | 8 / 1 | 0 ms | -3.5 ms | Rejected: capture defect in boundary window |
| `queue-timestamped-repeat2` | 13 / 1 | 0 ms | +2 ms | Rejected: capture defect in boundary window |
| `control-contiguous-timestamped` (one WAV, no queue) | Global capture imperfect | 0 ms | +4 ms | Estimator/control reference |
| `control-gap-timestamped` (exact 53 ms zero region) | No packet defect at gap | 43 ms | +30 ms | Confirms silence-threshold/output-tail bias |

The two accepted local boundaries show no detected quiet interval at the stated threshold/resolution. Neither complete recording is globally perfect: `queue-timestamped` has 19 missing frames and 5 discontinuities elsewhere; repeat1 has 106 missing frames and 5 discontinuities elsewhere. Missing frames are retained as zeros. Do not claim mathematical zero gap, full-recording capture integrity, subjective gaplessness or a complete player performance pass.

The known 53 ms source silence produced only 43 ms below -50 dBFS. This is consistent with the measured first-tone tail extending about 10 ms into the silent region; the test does not isolate the responsible device DSP. The midpoint between last dominant 440 Hz and first dominant 880 Hz lies inside a deliberate gap, so its +30 ms is not a gap duration. For contiguous playback, queue offsets +2/+4 ms match the single-WAV +4 ms control within the 25 ms analysis window uncertainty.

At 14:11 attempts failed with BASS_ERROR_BUSY (46) while the player held the endpoint; those attempts were discarded. The player was independently confirmed absent before repeat runs. Earlier control/queue recordings predate that player session. Product startup and source-address log lines are not included here.

Native lifecycle run `lifecycle-timestamped`: exit 0; tempo topology 6/6, queued transitions 4/4, cancellation cycles 20/20, final end callback exactly once per output mode; summary errors 0, ends 22, failures 0. Preload times: 8.5315, 0.7771, 0.8139, 0.9263 ms. Native harness idle for 15 seconds: machine CPU 0%, working set 38,821,888 bytes. This is not the full WinUI process baseline.

Exclusive `exclusive-timestamped`: load/play/preload/consume succeeded; system loopback returned COM 0x88890004 after the exclusive stream invalidated the shared capture endpoint, with zero samples and `UNMEASURABLE_NO_TWO_TONES`. Physical exclusive gap: **NOT RUN**, requiring a separate recording device or validated physical loopback route.

Original log excerpts, 21 lines total:

```text
"playStartedUtc": "2026-12-14T05:56:41.9210379+00:00",
"handoffObservedUtc": "2026-12-14T05:56:42.9029973+00:00",
"aroundHandoffLongestQuietMs": 0,
"estimatedBoundaryOffsetMs": 2.000000000000224,
"playStartedUtc": "2026-12-14T06:19:57.5119007+00:00",
"handoffObservedUtc": "2026-12-14T06:19:58.4933283+00:00",
"missingFrames": 0,
"overlapFrames": 0,
"discontinuities": 0,
"timestampErrors": 0,
"valid": true
"aroundHandoffLongestQuietMs": 0,
"estimatedBoundaryOffsetMs": 4.0000000000000036,
"controlGapSeconds": 0.053,
"aroundHandoffLongestQuietMs": 43,
"measurementStatus": "UNMEASURABLE_NO_TWO_TONES",
"frames": 0,
"cpuMachinePercent": 0,
"workingSetBytes": 38821888,
"errors": 0,
"failures": 0
```

Reproduce from repository root with the player stopped, and choose an output directory outside the checkout:

```powershell
$project = './tests/audio-regression/audio-regression.csproj'
$libs = (Resolve-Path './UntamedMusicPlayer/Libraries/x64').Path
$output = Join-Path $env:TEMP 'sampan-audio-regression'
dotnet build $project -c Release -v:q
dotnet run --project $project -c Release --no-build -- $libs (Join-Path $output 'lifecycle')
dotnet run --project $project -c Release --no-build -- $libs (Join-Path $output 'control') loopback shared control
dotnet run --project $project -c Release --no-build -- $libs (Join-Path $output 'control-gap') loopback shared control-gap
dotnet run --project $project -c Release --no-build -- $libs (Join-Path $output 'queue') loopback shared queue
dotnet run --project $project -c Release --no-build -- $libs (Join-Path $output 'exclusive') loopback exclusive queue
```

Use .NET 11 SDK. Command exit 0 verifies export lifecycle, not acoustic acceptance; inspect both detected tones and the packet integrity report. See `tests/audio-regression/README.md` for limits.

Queue mutation at the handoff was reviewed and hardened: after native promotion, if the entry was removed before UI reconciliation, UI/SMTC now adopt the promoted song and retain the nearest valid queue index so subsequent next-track navigation follows the updated queue. This narrow interleaving has not been reproduced in UI playback.

Remaining: three-track live-album listening, cross-album listening, full WinUI rapid-next regression and physical exclusive continuity are **NOT RUN**. Local playback and subjective tests require the intended album/device; synthetic shared output cannot replace them.

Known timing limitation: transition consumption is a mix-time event. In the first accepted queue run it is observed about 0.982 s after play, while the recorded tone handoff occurs about 2.024 s after recorded onset. With a 1.5 s BASS render buffer, UI/SMTC metadata can lead audible output by roughly one second. Reattaching EQ at consume has no demonstrated failure here; no speculative EQ fix is claimed.

Static review found Pause incremented the playback request version without carrying that version into armed/retired gapless metadata, which could make a queued mix-time transition fail its managed version check and leave the UI on the previous title. Integration now refreshes both armed and retired plan versions in `RefreshGaplessPlayRequestVersion` during Pause. The main delivery report owns final-build verification for that integration edit; the native harness above does not exercise the managed pause race.

Remaining static risk: if the queue entry for a transition is removed after the audio is already mixed but before UI reconciliation, `ConsumeGaplessTransitionAsync` sees `IndexOf(plan.Entry) < 0` and returns after native consumption. The engine has moved to the next audio stream while `SharedPlaybackState` still describes the old track. Consider a defined recovery path (reconcile the consumed song or reload the currently selected queue entry) before treating queue mutation exactly at the boundary as fully handled. This interleaving has not been reproduced in UI playback.

## ROLLBACK

Gapless and normalization share the same native engine file, so they were committed together as `PENDING`. Roll back that integrated audio commit with `git revert b035b7a45d6ef6ff4314c992462fd719449660eb`, then rebuild managed and native outputs. Do not reset or replace the shared native file. Raw external recordings require no product rollback.
