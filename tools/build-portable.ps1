[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$Dotnet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -lt 7) { throw 'Use PowerShell 7 or later.' }
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw "Output already exists; preserving it: $output" }
$dotnetCommand = Get-Command $Dotnet -ErrorAction Stop
$project = Join-Path $repo 'UntamedMusicPlayer/UntamedMusicPlayer.csproj'
& $dotnetCommand.Source publish $project -c Release -p:Platform=x64 -r win-x64 `
    -p:PublishProfile=win-x64-portable -p:PublishAot=false -p:PublishTrimmed=false `
    "-p:PublishDir=$($output.TrimEnd('\', '/'))/" -m:1 -nr:false --nologo -v:minimal
if ($LASTEXITCODE -ne 0) { throw "Portable publish failed: $LASTEXITCODE. Inspect the partial output before retrying." }
$required = @('SampanMusic.exe', 'SampanMusic.dll', 'SampanMusic.pri', 'SampanMusic.deps.json',
    'SampanMusic.runtimeconfig.json', 'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll',
    'Microsoft.ui.xaml.dll', 'Microsoft.WindowsAppRuntime.dll',
    'Microsoft.WindowsAppRuntime.Bootstrap.dll', 'BassAudioEngine.dll',
    'bass.dll', 'bass_fx.dll', 'bassmix.dll', 'basswasapi.dll', '声音工作室快速上手.md')
foreach ($name in $required) {
    if (!(Test-Path -LiteralPath (Join-Path $output $name) -PathType Leaf)) { throw "Missing portable dependency: $name" }
}
$exe = Get-Item -LiteralPath (Join-Path $output 'SampanMusic.exe')
[pscustomobject]@{
    OutputDirectory = $output
    Version = $exe.VersionInfo.FileVersion
    ExeSHA256 = (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash
    Signature = (Get-AuthenticodeSignature -LiteralPath $exe.FullName).Status.ToString()
    Boundary = 'Build and dependency check only. Launch/UI/audio acceptance is separate.'
} | Format-List
