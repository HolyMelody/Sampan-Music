# Loudness normalization verification

## MODIFIED

- `UntamedMusicPlayer/Playback/AudioEngine.Loudness.cs`: cancellation now disposes the scan `CancellationTokenSource` only after its worker finishes, so a slow native open/read cannot race a disposed token wait handle. Successful scan logs no longer include the local file path.
- `BassAudioEngine/normalization_gain.h` and `BassAudioEngine/loudness_scanner.cpp`: existing scan, true peak, gain smoothing, and scanner implementation were reviewed; this C line made no native source edits.
- `tests/loudness/Program.cs`, `tests/loudness/audio-loudness-verification.csproj`, and `tests/loudness/README.md`: added reproducible standalone measurement tooling and instructions. The harness accepts explicit input files and rejects incomplete gain captures.

## DIFF

Gain uses `min(clamp(targetLUFS - integratedLUFS, -60, +24), -1 dBTP - measuredTruePeak)`. The native gain DSP uses a single-pole coefficient `exp(-1 / (0.2 * sampleRate))`, with one shared gain applied to all channels. The background scanner opens and reads off the UI thread, runs at lowest priority, waits for at least 30 seconds of user inactivity, pauses during playback/library loading, and persists resumable file measurements keyed by path plus size and write timestamp.

## VERIFICATION

The test project built with 0 warnings and 0 errors after restore. Use a local audio file as the input; these commands do not embed local usernames or paths:

```powershell
$repo = (Get-Location).Path
$dotnet = 'dotnet'
$native = Join-Path $repo 'UntamedMusicPlayer/Libraries/x64'
$project = Join-Path $repo 'tests/loudness/audio-loudness-verification.csproj'
$out = Join-Path $env:TEMP 'sampan-loudness-check'
& $dotnet build $project -c Release -v:q
& $dotnet run --project $project -c Release --no-build -- $native $out measure '<audio-file-1>' '<audio-file-2>'
& $dotnet run --project $project -c Release --no-build -- $native $out scan '<long-audio-file>'
& $dotnet run --project $project -c Release --no-build -- $native $out gain
& $dotnet run --project $project -c Release --no-build -- $native $out analyze (Join-Path $out 'gain-loopback.wav')
```

Standalone scan benchmark: two 30-second negative-control windows measured 0% and 0.065103% machine CPU, mean 0.032551%. The 30-second scan window measured 0.225543%, an increase of 0.192991 percentage points. It used 8 logical processors, 201 reads, and 437.5 ms of scanner-thread CPU; the 270.686 ms native open was outside the timed scan. Working set rose from 32,931,840 bytes at the last negative control to 40,927,232 bytes after open and scan, an increase of 7,995,392 bytes. From the initial 25,886,720-byte process baseline to the final sample it increased by 14,778,368 bytes. Both values are within the +0.3 percentage-point CPU and +20 MB working-set limits for this standalone harness. Full-player CPU and memory measurements are **NOT RUN**.

Two real local files were measured. The target and peak-limited gain calculation predicts -18 LUFS for each:

| Input | Integrated loudness | True peak | Calculated gain | Predicted result | Scan time |
|---|---:|---:|---:|---:|---:|
| FLAC, 50,007,437 bytes | -11.189930916 LUFS | -0.244658894 dBTP | -6.810069084 dB | -18.000000000 LUFS | 4,260.897 ms |
| MP3, 10,221,236 bytes | -13.805894852 LUFS | +0.124883015 dBTP | -4.194105148 dB | -18.000000000 LUFS | 4,480.951 ms |
| Synthetic 997 Hz tone, 1,920,044 bytes | -8.750000000 LUFS | -8.720102206 dBTP | -9.250000000 dB | -18.000000000 LUFS | 222.121 ms |

The synthetic tone validates calculation behavior and is not a song. Only two real local songs were available for this measurement. Three-song listening is **NOT RUN**.

The actual WASAPI loopback capture was 48 kHz, stereo float32. It was analyzed with 10 ms RMS windows and fitted transition times to account for endpoint buffering. Baseline was -22.053993 dBFS; a native 0 dB gain change measured -0.000323 dB; the -6 dB plateau measured -5.991583 dB over the steady window from 5.65 to 7.04 seconds; returning to 0 dB left -0.089506 dB. Both decrease and recovery fitted a 200.000 ms time constant, with amplitude RMSE 0.001422 and 0.001563 respectively. The old binary A/B measurement and full-player listening are **NOT RUN**.

Representative raw measurements, with machine-local paths removed:

```text
{"test":"throttled-scan","data":{"measurementStatus":"VALID","cpuMachinePercent":0.2255427374,"baselineMeanCpuMachinePercent":0.0325513194,"deltaCpuMachinePercent":0.1929914180,"workingSetDeltaBytes":14778368,"elapsedMilliseconds":30308.8345,"chunks":201,"status":0,"readThreadCpuMilliseconds":437.5,"processors":8}}
{"test":"file-measurement","data":{"valid":true,"lufs":-11.18993091583252,"truePeakDbfs":-0.244658893581855,"gainDb":-6.8100690841674805,"predictedNormalizedLufs":-18,"elapsedMs":4260.8969}}
{"test":"file-measurement","data":{"valid":true,"lufs":-13.80589485168457,"truePeakDbfs":0.12488301463128294,"gainDb":-4.19410514831543,"predictedNormalizedLufs":-18,"elapsedMs":4480.9511}}
{"test":"file-measurement","data":{"valid":true,"lufs":-8.75,"truePeakDbfs":-8.720102206324084,"gainDb":-9.25,"predictedNormalizedLufs":-18,"elapsedMs":222.1212,"source":"synthetic 997 Hz tone"}}
{"test":"gain-loopback-analysis","data":{"baselineRmsDbfs":-22.0539927724,"zeroChangeDb":-0.0003230809,"reducedChangeDb":-5.9915827948,"steadyWindowSeconds":"5.65-7.04","restoredChangeDb":-0.0895058699,"decreaseFit":{"fitStartSeconds":4.65,"timeConstantMilliseconds":200.000,"rmseAmplitude":0.001422},"increaseFit":{"fitStartSeconds":7.24,"timeConstantMilliseconds":200.000,"rmseAmplitude":0.001563}}}
```

**NOT RUN:** full-player scan CPU/working set, three real-song listening, old-binary output A/B, and scan-cache restart/cancellation through the full application. Harness values do not substitute for these application checks.

## ROLLBACK

Loudness and gapless share the native audio engine source and were integrated in commit `b035b7a45d6ef6ff4314c992462fd719449660eb`. Roll back the integrated audio commit with `git revert b035b7a45d6ef6ff4314c992462fd719449660eb`, then rebuild native and managed outputs. Do not reset or replace the shared native file.
