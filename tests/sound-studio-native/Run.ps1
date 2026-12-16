[CmdletBinding()]
param([string]$OutputDirectory = 'D:/Melody/tools/sound-studio-offline')
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$toolset = 'C:/Program Files (x86)/Microsoft Visual Studio/2022/BuildTools/VC/Tools/MSVC/14.44.35207'
$sdk = 'C:/Program Files (x86)/Windows Kits/10'
$sdkVersion = '10.0.26100.0'
$compiler = Join-Path $toolset 'bin/Hostx64/x64/cl.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw 'MSVC v143 compiler unavailable.' }
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$previousInclude = $env:INCLUDE
$previousLib = $env:LIB
try {
    $env:INCLUDE = @((Join-Path $toolset 'include'), (Join-Path $sdk "Include/$sdkVersion/ucrt"),
        (Join-Path $sdk "Include/$sdkVersion/um"), (Join-Path $sdk "Include/$sdkVersion/shared")) -join ';'
    $env:LIB = @((Join-Path $toolset 'lib/x64'), (Join-Path $sdk "Lib/$sdkVersion/ucrt/x64"),
        (Join-Path $sdk "Lib/$sdkVersion/um/x64"), (Join-Path $repo 'BassAudioEngine/Libraries/x64')) -join ';'
    Push-Location $OutputDirectory
    try {
        & $compiler /nologo /EHsc /O2 /MT /std:c++latest /utf-8 /DBASSAUDIOENGINE_EXPORTS /DBASSAUDIOENGINE_TEST "$PSScriptRoot/offline.cpp" "$repo/BassAudioEngine/loudness_scanner.cpp" /Fe:offline.exe /link bass.lib bass_fx.lib bassmix.lib basswasapi.lib
        if ($LASTEXITCODE -ne 0) { throw "Native test compile failed: $LASTEXITCODE" }
        foreach ($name in @('bass.dll','bass_fx.dll','bassmix.dll','basswasapi.dll')) {
            Copy-Item -LiteralPath (Join-Path $repo "UntamedMusicPlayer/Libraries/x64/$name") -Destination $OutputDirectory -Force
        }
        & ./offline.exe $OutputDirectory | Tee-Object -FilePath results.txt
        if ($LASTEXITCODE -ne 0) { throw "Offline DSP checks failed: $LASTEXITCODE" }
    } finally { Pop-Location }
} finally {
    $env:INCLUDE = $previousInclude
    $env:LIB = $previousLib
}
