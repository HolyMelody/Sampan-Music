# BASS BeatDecode grid investigation

## Reproduction

Run ./tests/sound-studio-native/RunBeatGrid.ps1 in PowerShell 7. It builds an offline diagnostic against the repository's existing x64 BASS DLLs and writes generated WAV fixtures and results.txt to %TEMP% by default. Pass -OutputDirectory to select another disposable output directory.

The tested binaries report BASS 2.4.18.3 (0x2041203) and BASS_FX 2.4.12.6 (0x2040c06). Fixtures are 44.1 kHz PCM16, mono and stereo; streams use BASS_STREAM_DECODE | BASS_SAMPLE_FLOAT | BASS_STREAM_PRESCAN | BASS_UNICODE. BeatDecodeGet receives an explicit positive end time and flags 0. Its callback uses the declared CALLBACK ABI and a fixed-size stack buffer.

| Synthetic fixture | BPM result | BeatDecode candidates | Interpretation |
| --- | ---: | --- | --- |
| 120 BPM impulse clicks, 8 s | 119.938 | 0 | Tempo estimate without a phase anchor |
| 100 BPM low kicks, 12 s | 99.981 | 2: 0.6029, 1.2023 s | Two candidates only |
| 128 BPM kick/snare/hat, 12 s | 128.076 | 2: 0.4778, 0.9391 s | Two candidates only |
| 120 BPM high hats, 8 s | 119.921 | 0 | Tempo estimate without a phase anchor |
| One 120 BPM low kick, 8 s | 0 | 0 | No usable tempo or grid |
| Reproduction click: 180 Hz cosine with 180-sample exponential decay every 0.5 s, 30 s | 119.930 | 1: 2.5020 s | Reproduces the one-callback case |

Mono and stereo returned the same BPM and candidate positions. Calling BPM decode first on the same decode stream did not change the BeatDecode result. All valid scans returned success, advanced the decode stream to the requested interval end, and left the source handle valid. BASS_FX_BPM_BeatFree succeeded afterward while leaving the source stream valid because BASS_FX_FREESOURCE was not set. A negative end time was rejected with BASS_ERROR_ILLPARAM (20); using endSec = -1 is therefore an invalid reproduction.

The BASS_FX 2.4.12 manual defines the function as operating on a decoding channel, lists BASS_FX_BPM_BKGRND and BASS_FX_FREESOURCE as its flags, and declares the callback as CALLBACK(DWORD chan, double beatpos, void* user). It describes callback results as beat-position candidates that should be checked against a separately detected BPM to discard harmonics/false hits and map the beat positions. BeatSetParameters uses bandwidth and center frequency in Hz and release time in milliseconds; this experiment used its documented defaults.

## Finding and scope decision

The 119.930 BPM estimate is a tempo value, not a complete grid. BeatDecode emits sparse candidate positions: the reproduction click yields one point, several other rhythmic fixtures yield none, and the kick/drum fixtures yield only two. That output does not validate phase consistency across the track or distinguish beat from half/double-time candidates. The documented approach treats BeatDecode output as candidate hits that must be checked against an independently estimated beat period; it does not promise one callback per beat. The available evidence is insufficient to enable quantized loop/roll or beat-scheduled effects for arbitrary tracks, so those controls remain unimplemented.

Manual cue/loop is also not implemented in this change. The current control surface is seconds-based (BaeGetPositionSeconds / BaeSetPositionSeconds). Seeking is synchronous under the engine mutex and can retry with 200 ms sleeps after BASS_ERROR_POSITION; codec seek granularity, mixer buffering, and output buffering add further uncertainty. It cannot support an audio-callback loop and cannot be described as sample-accurate across formats. A future manual loop needs precomputed sample positions and audio-block boundary scheduling, followed by format-specific boundary measurements.

## Compatibility and licensing

No new dependency or copied third-party source was added. StemDeck's AGPL-3.0-only DJ files were read only as behavioral reference; no StemDeck implementation or model was migrated. Mixxx's GPL-family loop behavior was likewise not copied. Existing BASS/BASS_FX binaries and the production audio chain were not changed. This investigation does not change Sampan's distribution-license obligations.

No UI, AI JSON DTO, EQ/DSP implementation, or UntamedMusicPlayer/AppPackagesSampanMusic_x64_Test files were changed.
