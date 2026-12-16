# Manual cue/loop feasibility on the current BASS chain

## Scope and command

This is an offline diagnostic only. It uses the repository's existing BASS 2.4.18.3 and BASSmix 2.4.12.0 DLLs with BASS_Init(0, ...) (no-sound device), generated PCM16 WAV fixtures, a decode mixer, and a preallocated mixer DSP capture buffer. It never starts the Sampan player, initializes a physical output device, changes system audio settings, or touches the protected AppPackages path.

Run in PowerShell 7:

    pwsh -NoProfile -File tests/sound-studio-native/RunCueLoop.ps1

The committed raw output is [cue-loop-results.txt](cue-loop-results.txt). The final run generated WAV fixtures and binaries under C:\Users\xyh\AppData\Local\Temp\sampan-cue-loop-final2-413cc1521c4b1\. I inspected that unique directory; it contains 12 WAV fixtures, the harness executable/object, the two copied existing DLLs, and results.txt. The repository audit directory .codex-audit-cueloop/ is an external audit artifact and is intentionally untracked.

## Matrix

The test matrix covers mono/stereo, 44.1/48 kHz, pulse-marked PCM fixtures, a 437 Hz continuous tone fixture, 250 ms and 1500 ms BASS buffer settings, direct source seek, mixer seek with BASS_POS_MIXER_RESET, 50 ms and 500 ms loops, repeated seek, pause/resume, stop, track replacement, sync removal, and free. The mixer ran at the same rate as each source; exclusive-mode resampling, tempo streams, compressed files, online streams, and the production API wrapper were not exercised. All callbacks use fixed arrays/atomics; no callback performs file/network I/O, sleeps, waits on an application mutex, or allocates.

## Results

- Source seek readback was exact at the requested sample in all tested formats (0 sample error). This is only source/decode position, not output audibility.
- Direct source seek left the mixer's heard-position estimate around the old position. With the production 1500 ms buffer, immediate post-seek estimates were about 3.6–3.7 s behind the requested 4.05 s. This path is unsuitable for a product cue in the current mixer chain.
- Mixer seek with BASS_POS_MIXER_RESET made the mixer heard-position estimate equal the requested 4.05 s. The source cursor then read about +882 samples at 44.1 kHz and +960 samples at 48 kHz (20 ms), consistent with the next render block advancing after the reset. Seek-call timings were below 1.4 ms in this no-sound run.
- The first marker after the seek call in the captured PCM was marker ID 9; its capture-frame location varied with the already-rendered buffer (for example, 33,957–42,720 frames in the final run). This is why the harness reports mixer position and capture-frame history separately; it does not convert that frame into a physical audible onset.
- Mix-time loop callbacks repeated the 50 ms and 500 ms spans. Loop callback seek failures were zero. Output pulse markers repeated at the requested loop start/end. However, the loop endpoint is a hard discontinuity for arbitrary material: on the 437 Hz tone, boundary jumps were 0.4595–0.6004 sample amplitude units versus ordinary adjacent steps of 0.0279–0.0304. That is a failed smoothness criterion and would be an audible click without a crossfade/ramp. The diagnostic process exited with code 0 because it validates API/lifecycle operations; that exit code does not mean the loop passed the click-free acceptance criterion.
- Buffer profiling showed first mix-time to play-time sync delays around 251–261 ms at a 250 ms configured buffer and 512–523 ms at a 1500 ms configured buffer. Mixer position offsets near the first play-time probe were about 250–256 ms and 1,034–1,059 ms, respectively; after seek playback ran for 1.8 s, steady offsets were about 1.49–1.51 s. The no-sound model is not a physical output latency measurement; it shows that render and play-time positions diverge with configured BASS buffer/history.
- DSP callback maximums were measured, not guessed: the committed raw run peaked at 0.0119 ms for the capture DSP callback and 0.0459 ms for the loop-seek callback. No capture overflow occurred. BASS CPU readings were approximately 0.25–0.65% in this diagnostic process. These are offline process measurements, not device guarantees; per-thread CPU time for an individual seek was not measured.
- Twenty lifecycle cycles per format performed repeated seek, pause/resume, stop, track replacement, sync removal and free. Late callbacks after free were 0; replacement callbacks were observed in every cycle.

| Rate/channels | Requested loop | Mixed output pulse interval | Tone boundary jump | Ordinary tone step |
| --- | --- | ---: | ---: | ---: |
| 44.1 kHz mono/stereo | 50 ms | 2,205 samples | 0.4618 | 0.0304 |
| 44.1 kHz mono/stereo | 500 ms | 22,050 samples | 0.5984 | 0.0304 |
| 48 kHz mono/stereo | 50 ms | 2,400 samples | 0.4595 | 0.0279 |
| 48 kHz mono/stereo | 500 ms | 24,000 samples | 0.6004 | 0.0279 |

The pulse interval matches the requested sample span, while the continuous-tone boundary jump is roughly 15–22 times the largest ordinary adjacent-sample step. That fails the smooth-loop criterion even though the diagnostic executable exited successfully.

## Acceptance decision

**Manual cue:** technically feasible only through a control-thread mixer seek that uses BASS_Mixer_ChannelSetPosition(..., BASS_POS_MIXER_RESET) and reports a source/mixer position separately. The current production BaeSetPositionSeconds path holds g_engineMutex and can sleep/retry for up to about one second, so it must not be called by an audio or sync callback. The offline result does not establish physical output latency or sample-accurate audible cueing.

**Manual loop:** not accepted as a product feature for arbitrary tracks. The mix-time POS callback can schedule a loop without allocation or lock contention in this harness, but the tone boundary test fails the smoothness criterion. A product loop needs a preallocated, render-thread-safe state machine plus a short boundary crossfade/ramp, and must be measured on each supported decoder/output mode before claiming click-free behavior.

Two non-quantized follow-up choices are available: (1) crossfade a short, preallocated tail/head window in the render path, which preserves the requested loop points but needs more state and careful stream-boundary handling; (2) snap manual endpoints to nearby zero crossings and apply a brief gain ramp, which is simpler but changes the requested loop length and can still fail on material without suitable crossings. Neither choice is implemented here.

**Hard acceptance criteria for a future implementation:** (1) mixer-reset seek's delay-compensated source position equals the requested sample within one frame; (2) the captured post-mix cue marker lands at its expected sample offset within one frame; (3) for this diagnostic tone, each loop-boundary sample delta is at most twice the largest ordinary adjacent-sample delta plus two PCM16 LSBs (a repeatable engineering gate, not a psychoacoustic standard); (4) no callback allocation, I/O, sleep, application-lock wait, late callback, or invalid-handle access; (5) physical-device latency is measured separately before making an audible-latency claim. Criterion (2) was not proven: the post-seek marker position in captured PCM varied with already-rendered buffering, and source/mixer readback does not establish the marker's audible output position. Physical-device capture is required to assess cue-output accuracy. The loop failed (3) by a wide margin.

## Thread, lifecycle, and dependency limits

The current engine's seek/free paths serialize on g_engineMutex; BaeSetPositionSeconds can hold that mutex while retrying with sleeps. OnPlaybackEndedSync uses atomics but can call InvokePlaybackCallbackSafely, which takes g_stallWorkersMutex and invokes the managed callback; OnStallSync takes that mutex and may start a worker whose path sleeps. Neither callback is suitable for loop processing. A loop callback must not call BaeSetPositionSeconds, BaeStop, or any path that takes an application mutex or sleeps. The harness deliberately uses direct BASS calls to isolate the render-thread loop operation.

No new dependency or third-party source was added. StemDeck AGPL-3.0-only and Mixxx GPL-family code were not copied. Existing BASS/BASSmix binaries and the production chain were unchanged.

## Non-quantized effect boundary

Without beat-grid phase, a future minimal DJ effect can expose manually controlled, free-running operations only: a low-pass sweep using BASS_ChannelSetFX(mixer, BASS_FX_BFX_BQF, priority), BASS_BFX_BQF_LOWPASS and the bounded fCenter cutoff, plus BASS_FXSetParameters; and a free-time delay using BASS_FX_BFX_ECHO4 with bounded fDelay (seconds), fFeedback, and fWetMix. Marshal parameter changes through the existing control path outside audio callbacks; rate-limit the sweep and verify coefficient-change smoothing before promising artifact-free motion. Fade wet mix to zero before removing effect handles and before freeing the owning stream. These are already declared in the repository BASS_FX header; no extra dependency is needed. No beat-scheduled or quantized behavior is justified by this investigation.
