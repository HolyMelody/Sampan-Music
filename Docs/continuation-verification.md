# Sampan Music continuation verification

Date: 2026-12-14 (Asia/Shanghai)
Branch: `main`

## Batch 1: audio shutdown and playback lifecycle

- **MODIFIED:** `BassAudioEngine` callback/worker shutdown, managed audio and queue disposal, awaited app cleanup, lifecycle diagnostics, and synchronized the shipped x64 native DLL with the source build.
- **DIFF:** Commit `0ffd85a` (`Harden audio shutdown and playback lifecycle`).
- **VERIFICATION:** Native x64 Release built with MSVC v143 / 14.44.35207. The generated DLL SHA256 is `62829D6F0497E84006FC338147C398551879E22B4EAC3B09B8CF4592E50ACB34`; product and packaged DLL hashes match. The managed Release build exited 0 with 0 errors and 8 warnings.
- **ROLLBACK:** `git revert 0ffd85a`. Rebuild the native and managed outputs afterward.

## Batch 2: online artwork, lyrics, cache, EQ, and packaging

- **MODIFIED:** Online artwork now loads after playable song details are created, not on the audio path's critical wait. Decoded bytes update SMTC and dynamic backgrounds; stale background extraction results are ignored. Lyrics provider matching/cancellation, persistent online cache controls, EQ settings, Sampan branding, and package copy scripts were completed. Regression harnesses cover cache and lyrics behavior.
- **DIFF:** Commit `a5f20cd` (`Complete online artwork and Sampan packaging`).
- **VERIFICATION:** Cache regression 27/27; lyrics regression 11/11; `git diff --check` clean; managed Release build succeeded. Package publish exited 0. Produced `UntamedMusicPlayer/AppPackages/SampanMusic_x64_Test/SampanMusic_x64.msix` and copied it to `E:/Users/xyh/Desktop/SampanMusic_x64.msix`. Package SHA256: `9007CEDCEB6EFCAA96F26481DCEBF3014AF389E9ABA016D1B402986CE7AD4FAC`. Desktop and repository package hashes match. The package contains `SampanMusic.exe`, `AppxManifest.xml`, and the native DLL matching the source build. Package identity remains `C19A3696.28439CB846862`, version `0.5.16.0`.
- **LIMITATION:** The MSIX is unsigned (`NotSigned`) and Windows cannot install it until a trusted signing certificate is configured. No certificate was created or installed. Publish also reported ImageSharp 2.1.9 vulnerability advisories, AOT/trim warnings, and no symbols package because `mspdbcmf.exe` was unavailable.
- **ROLLBACK:** `git revert a5f20cd`.

## Not run

No player was launched and no audio device was disturbed for this continuation. Full UI acceptance, live external-source/weak-network behavior, Bluetooth output switching, and physical exclusive-mode gapless playback remain **NOT RUN**. The sudden-exit cause remains unconfirmed: current evidence contains no matching Windows crash event or WER report.

The first packaging attempt placed an extra generated directory at `UntamedMusicPlayer/AppPackagesSampanMusic_x64_Test` because the package output path lacked a trailing separator. The script was fixed and the second publish succeeded under `UntamedMusicPlayer/AppPackages`. The first attempt's untracked directory could not be removed because the execution policy rejected recursive deletion; it is not staged or committed.
