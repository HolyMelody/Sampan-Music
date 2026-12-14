# Loudness verification harness

The .NET 11 harness measures audio files through BASSloud, computes the same LUFS/true-peak gain formula used by the player, records and analyses a WASAPI loopback gain ramp, and measures a 30-second throttled scan window. It is a standalone measurement harness, not the full WinUI application.

Build (restore once if needed):

```powershell
& 'C:/Users/xyh/.dotnet11/sdk/dotnet.exe' build 'D:/Melody/untamed/tests/loudness/audio-loudness-verification.csproj' -c Release -v:q
```

Modes:

```powershell
# File LUFS, true peak, and gain calculation
& 'C:/Users/xyh/.dotnet11/sdk/dotnet.exe' run --project 'D:/Melody/untamed/tests/loudness/audio-loudness-verification.csproj' -c Release --no-build -- 'D:/Melody/untamed/UntamedMusicPlayer/Libraries/x64' '<output-dir>' measure '<audio-file-1>' '<audio-file-2>'

# CPU scan; two 30-second negative controls precede the scan window
& 'C:/Users/xyh/.dotnet11/sdk/dotnet.exe' run --project 'D:/Melody/untamed/tests/loudness/audio-loudness-verification.csproj' -c Release --no-build -- 'D:/Melody/untamed/UntamedMusicPlayer/Libraries/x64' '<output-dir>' scan '<long-audio-file>'

# WASAPI output gain ramp and analysis
& 'C:/Users/xyh/.dotnet11/sdk/dotnet.exe' run --project 'D:/Melody/untamed/tests/loudness/audio-loudness-verification.csproj' -c Release --no-build -- 'D:/Melody/untamed/UntamedMusicPlayer/Libraries/x64' '<output-dir>' gain
& 'C:/Users/xyh/.dotnet11/sdk/dotnet.exe' run --project 'D:/Melody/untamed/tests/loudness/audio-loudness-verification.csproj' -c Release --no-build -- 'D:/Melody/untamed/UntamedMusicPlayer/Libraries/x64' '<output-dir>' analyze '<captured-gain-loopback.wav>'
```

Treat CPU data as valid only when JSON reports `measurementStatus=VALID`, a positive read count, and `completed=true`. The file open is outside the timed scan window. CPU percentages are normalized by logical processor count. The player idle-input gate is not exercised, and standalone numbers do not substitute for whole-player measurement.

## Evidence collected 2026-12-14

- Idle negative controls, same harness process, 2 × 30 seconds: 0% and 0.065103% machine CPU; mean 0.032551%. Eight logical processors.
- Throttled scan window, 30 seconds: 0.225543% CPU, +0.192991 percentage points above the negative-control mean. BASSloud open (270.686 ms) was excluded. 201 reads and 437.5 ms reader-thread CPU. Working set increased from 32,931,840 bytes at the last negative control to 40,927,232 bytes after scan open and scan (+7,995,392 bytes). Whole process increased +14,778,368 bytes from its initial 25,886,720 bytes across negative controls, scan open, and scan.
- Real FLAC: -11.189930916 LUFS, -0.244658894 dBTP, gain -6.810069084 dB, predicted -18 LUFS.
- Real MP3: -13.805894852 LUFS, +0.124883015 dBTP, gain -4.194105148 dB, predicted -18 LUFS.
- Synthetic 997 Hz tone (not a song): -8.75 LUFS, -8.720102206 dBTP, gain -9.25 dB, predicted -18 LUFS.
- WASAPI loopback: 48 kHz stereo float32, 10 ms RMS windows. Baseline -22.053993 dBFS; 0 dB change -0.000323 dB; measured -6 dB plateau -5.991583 dB; restored-to-zero residual -0.089506 dB. Decrease/recovery fits were both 200.000 ms, with amplitude RMSE 0.001422/0.001563. Old binary A/B and full-player listening remain NOT RUN.

Raw WAV/JSON artifacts remain outside the repository under the local audio-loudness-verification output folders. No captures or local user paths are committed.
