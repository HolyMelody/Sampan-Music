[CmdletBinding()]
param([string]$OutputDirectory = (Join-Path $env:TEMP ('sampan-bass-cue-loop-' + [guid]::NewGuid().ToString('N'))))
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$toolset = 'C:/Program Files (x86)/Microsoft Visual Studio/2022/BuildTools/VC/Tools/MSVC/14.44.35207'
$sdk = 'C:/Program Files (x86)/Windows Kits/10'
$sdkVersion = '10.0.26100.0'
$compiler = Join-Path $toolset 'bin/Hostx64/x64/cl.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw 'MSVC x64 compiler unavailable.' }
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$OutputDirectory = (Resolve-Path $OutputDirectory).Path
$env:INCLUDE = @((Join-Path $toolset 'include'), (Join-Path $sdk "Include/$sdkVersion/ucrt"),
    (Join-Path $sdk "Include/$sdkVersion/um"), (Join-Path $sdk "Include/$sdkVersion/shared")) -join ';'
$env:LIB = @((Join-Path $toolset 'lib/x64'), (Join-Path $sdk "Lib/$sdkVersion/ucrt/x64"),
    (Join-Path $sdk "Lib/$sdkVersion/um/x64"), (Join-Path $repo 'BassAudioEngine/Libraries/x64')) -join ';'
Push-Location $OutputDirectory
try {
    & $compiler /nologo /EHsc /O2 /std:c++latest /utf-8 "$PSScriptRoot/cue_loop.cpp" /Fe:cue_loop.exe /link bass.lib bassmix.lib
    if ($LASTEXITCODE -ne 0) { throw "Cue/loop harness compile failed: $LASTEXITCODE" }
    foreach ($name in @('bass.dll', 'bassmix.dll')) {
        Copy-Item -LiteralPath (Join-Path $repo "UntamedMusicPlayer/Libraries/x64/$name") -Destination $OutputDirectory -Force
    }
    & ./cue_loop.exe $OutputDirectory | Tee-Object -FilePath (Join-Path $OutputDirectory 'results.txt')
    if ($LASTEXITCODE -ne 0) { throw "Cue/loop diagnostic failed: $LASTEXITCODE" }
} finally { Pop-Location }
