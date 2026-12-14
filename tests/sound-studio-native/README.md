# Offline Sound Studio checks

Run `./tests/sound-studio-native/Run.ps1` using PowerShell 7 on the configured Windows build host. The script compiles the production native implementation into a decode-only test executable with MSVC v143 and the Windows 10.0.26100.0 SDK. Its optional `-OutputDirectory` keeps fixtures and results outside the application.

The harness selects BASS device 0 (no sound), generates its own WAV fixtures, and reads decoded float PCM in memory. It never opens a physical playback endpoint or stops an existing player process. It checks ten EQ center gains and automatic headroom, independent pitch/frequency and tempo/duration at 25%, 50%, 75%, 100%, 125%, 150% and 200%, reverb decay with EQ bypassed, invalid input sanitization and repeated effect teardown. The current suite has 72 assertions.

The exact production `.cpp` is included in the test translation unit, so failures exercise that effect implementation rather than a parallel mock. This does not test acoustic listening quality, Bluetooth switching, exclusive hardware output, the managed UI, or the installed deployment path. Those need separate acceptance.
