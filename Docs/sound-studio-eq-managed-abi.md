# Sound Studio EQ managed ABI and transition results

## Managed ABI

`EqualizerFilter` is an explicit sequential-layout compatible structure (`Pack = 8`, 40 bytes): `Type` is a 32-bit enum at offset 0, padding occupies bytes 4–7, and `FrequencyHz`, `GainDb`, `Q`, and `ShelfSlope` are 64-bit doubles at offsets 8, 16, 24, and 32. Native compile-time assertions and managed runtime assertions check this layout. Native BOOL values map to 32-bit `int`, counts to `uint`, and arrays are passed as pinned pointers with the same 40-byte stride.

Public low-level API in `UntamedMusicPlayer.Playback.AudioEngine`:

```csharp
static bool SetParametricEqualizer(ReadOnlySpan<EqualizerFilter> filters, double sampleRate,
    bool enabled = true, double preampDb = 0, bool automaticHeadroom = true);
static bool GetEqualizerResponse(ReadOnlySpan<EqualizerFilter> filters, double sampleRate,
    ReadOnlySpan<double> frequenciesHz, Span<double> responseDb);
static bool EstimateEqualizerPeak(ReadOnlySpan<EqualizerFilter> filters, double sampleRate,
    double sourcePeakDbfs, double preampDb, bool automaticHeadroom, out double estimatedPeakDbfs);
```

Filters are limited to 10. Frequency is 20 Hz to strictly below Nyquist; gain is -12 to +12 dB; peaking Q is 0.25–10 (after conversion, BASS bandwidth must remain 0.1 to below 9.9 octaves); shelf slope is 0.1–1.0; preamp is -24 to 0 dB; source peak hint is -120 to +24 dBFS. Native validates independently against the active stream sample rate. `false` means validation/rejection or effect installation failure; setter failure leaves the previous native config and FX handles intact for the tested allocation and parameter-setting failure paths. It does not mean the operation is sample-atomic.

The ten-band await adapter is `Task<bool> ApplyEqualizer10Async(ReadOnlyMemory<double> bandsDb, bool enabled = true, double preampDb = 0, bool automaticHeadroom = true, double sampleRate = 48000)`. It requires exactly ten finite gains in -12..+12 dB, snapshots them, maps the fixed legacy centers to peaking filters, and completes with the actual native bool on the playback queue. A false result includes invalid input, disposed queue, active-output rejection, and native install failure. The application must pause or stop output before applying and may resume after `true`.

Legacy BASS_BFX_BQF `fQ = 0.7` semantics differ from the standard parametric Q exposed here. Parametric Q is converted to BASS octave bandwidth and sent with `fQ = 0`; shelf slope is sent through BASS `fS`. This adapter therefore maps ten center gains but does not promise a bit-identical curve to legacy ten-band filters.

## Transition harness

The no-sound BASS decode-only harness uses a 44.1 kHz stereo 1 kHz sine. `boundaryDelta` is the absolute difference between the changed sample step and the steady-state target step. `residualRms` compares the next 100 ms with a separately rendered target. The harness reports these values but does not impose a pass threshold for click audibility. `applyUs` is only synchronous API execution time between offline reads, not device scheduling or listener latency.

| Change | Boundary delta | Residual RMS | Peak dBFS | Apply μs | Active EQ FX |
|---|---:|---:|---:|---:|---:|
| Frequency | 0.0171386 | 0.00292426 | -11.9098 | 27.2 | 1 |
| Gain | 0.0388380 | 0.00182591 | -18.2596 | 17.3 | 1 |
| Filter type | 0.0263953 | 0.00348054 | -12.6117 | 17.1 | 1 |
| Preamp | 0.0258553 | 0.00257914 | -14.7471 | 21.1 | 1 |
| Global bypass | 0.0258694 | 0 | -14.7474 | 9.3 | 0 |
| Single filter disable | 0.0516154 | 0.00514605 | -8.74707 | 19.0 | 1 |
| Legacy to parametric | 0.00000844151 | 0.00514605 | -8.74707 | 12.7 | 1 |
| Parametric to legacy | 0.00000620633 | 0.00512017 | -8.74707 | 15.0 | 1 |
| 12 rapid setters between reads | 0 | 0 | -14.7474 | 49.1 | 0 |

The rapid-setter zero is not evidence of smooth live updates: all calls execute between offline reads. A setter applied while actual shared or WASAPI output is active is rejected by the production guard; output-active rejection and pause/resume were not exercised against a physical device in this harness. Stream replacement, close, and 20 load/free cycles were exercised offline, with no stale DSP owner detected. Seek and physical pause/resume remain unverified. Do not claim click-free live changes, headphone validation, hard limiting, or true-peak protection. Applying EQ while paused and then resuming is the intended first-release workflow, pending device validation.

With no stream, setter success means the validated configuration was stored; it cannot certify a later stream's FX installation. The existing legacy void setters and lifecycle `ApplyEqualizerUnsafe` still rebuild FX without this setter's transaction result. Failure of a later lifecycle reapplication remains a limitation.

Candidate FX are built before old EQ FX are removed. If candidate allocation or parameter setup fails, temporary FX are removed and the previous configuration remains. Smooth crossfading is not implemented; dual-chain switching remains a possible follow-up if device testing establishes that paused application is insufficient. No new dependency or external DSP code was added.

## Reproduction and artifacts

Run from the isolated checkout using PowerShell 7:

```powershell
& ./tests/sound-studio-native/Run.ps1 -OutputDirectory (Join-Path (Get-Location) '.verify-eqtransition-final')
& 'C:/Program Files (x86)/Microsoft Visual Studio/2022/BuildTools/MSBuild/Current/Bin/MSBuild.exe' BassAudioEngine/BassAudioEngine.vcxproj /m:1 /p:Configuration=Release /p:Platform=x64 /p:PlatformToolset=v143 /verbosity:minimal
& 'D:/Melody/.tools/dotnet-sdk-10.0.405/dotnet.exe' restore tests/sound-studio-interop/sound-studio-interop.csproj
& 'D:/Melody/.tools/dotnet-sdk-10.0.405/dotnet.exe' run --project tests/sound-studio-interop/sound-studio-interop.csproj -c Release
& 'D:/Melody/.tools/dotnet-sdk-10.0.405/dotnet.exe' restore UntamedMusicPlayer/UntamedMusicPlayer.csproj -p:Platform=x64
& 'D:/Melody/.tools/dotnet-sdk-10.0.405/dotnet.exe' build UntamedMusicPlayer/UntamedMusicPlayer.csproj -c Release -p:Platform=x64 --no-restore -p:UseSharedCompilation=false
```

Final native run: exit 0, 105 checks; raw log `.verify-eqtransition-final/results.txt`, executable `.verify-eqtransition-final/offline.exe`. Release x64 DLL build: exit 0; output `BassAudioEngine/UntamedMusicPlayer/Libraries/x64/BassAudioEngine.dll`. Managed interop: exit 0, 12 checks; output `tests/sound-studio-interop/bin/Release/net10.0-windows/sound-studio-interop.exe`. Full application build: exit 0, 41 warnings, 0 errors; output `UntamedMusicPlayer/bin/x64/Release/net10.0-windows10.0.26100.0/win-x64/SampanMusic.dll`. Generated binaries and logs are not committed.

The ten-band adapter was added after those builds. It was statically reviewed against the existing generic playback queue, but its compilation, queue admission/disposal behavior, and real playback application have not been run: the coordinator paused new builds/tests to conserve shared host resources. Its implementation returns the native bool rather than a queued void operation's completion. Integration must validate it before claiming acceptance.

Additional limits: no handle-reuse update experiment or dual-chain crossfade was completed; the bundled initially-bypassed BQF experiment was rejected by BASS_FX and was not retained. No concurrent decode-reader stress or effect-removal-failure injection was run. Existing lifecycle rebuilding is outside the new setter transaction. No new third-party license or binary is introduced; existing BASS/BASS_FX obligations are unchanged.
