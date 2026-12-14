[CmdletBinding()]
param(
    [switch]$NoDesktopCopy
)

$ErrorActionPreference = 'Stop'
$dotnet = 'C:\Users\xyh\.dotnet11\sdk\dotnet.exe'
$project = Join-Path $PSScriptRoot '..\UntamedMusicPlayer\UntamedMusicPlayer.csproj'
$project = [System.IO.Path]::GetFullPath($project)
$packageRoot = (Join-Path (Split-Path -Parent $project) 'AppPackages') + [IO.Path]::DirectorySeparatorChar
$desktop = [Environment]::GetFolderPath([Environment+SpecialFolder]::DesktopDirectory)
$desktopCopy = if ($NoDesktopCopy) { 'false' } else { 'true' }

if (-not (Test-Path -LiteralPath $dotnet -PathType Leaf)) {
    throw ".NET SDK executable not found: $dotnet"
}
if (-not (Test-Path -LiteralPath $project -PathType Leaf)) {
    throw "Project file not found: $project"
}

$arguments = @(
    'publish', $project,
    '-c', 'Release',
    '-p:Platform=x64',
    '-p:RuntimeIdentifier=win-x64',
    '-p:GenerateAppxPackageOnBuild=true',
    '-p:AppxPackageSigningEnabled=false',
    '-p:GenerateTemporaryStoreCertificate=false',
    '-p:GenerateTestArtifacts=true',
    "-p:AppxPackageDir=$packageRoot",
    "-p:CopySampanPackageToDesktop=$desktopCopy",
    "-p:SampanDesktopDirectory=$desktop"
)

$buildStartedAt = (Get-Date).ToUniversalTime().AddSeconds(-1)
& $dotnet @arguments
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$package = Get-ChildItem -LiteralPath $packageRoot -Filter 'SampanMusic_x64.msix' -File -Recurse -ErrorAction SilentlyContinue |
    Where-Object { $_.LastWriteTimeUtc -ge $buildStartedAt } |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1

if ($null -eq $package) {
    throw "Build succeeded but SampanMusic_x64.msix was not found under $packageRoot"
}

Write-Host "Generated MSIX: $($package.FullName)"
if (-not $NoDesktopCopy) {
    Write-Host "Desktop copy:   $(Join-Path $desktop $package.Name)"
}

Write-Warning 'This is an unsigned development package. Windows will not install it until a trusted signing certificate is configured. No certificate was created or installed.'
