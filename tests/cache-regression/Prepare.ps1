$ErrorActionPreference='Stop'
$repositoryRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$source = Join-Path $repositoryRoot 'UntamedMusicPlayer/Services/OnlinePlaybackCache.cs'
$text = Get-Content -LiteralPath $source -Raw
$needle = @'
    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UntamedMusicPlayer", "OnlineCache");
'@
$normalized = $text.Replace("`r`n", "`n")
if (-not $normalized.Contains($needle.Replace("`r`n", "`n"))) { throw 'Cache root declaration changed; review the test isolation transform.' }
$replacement = '    private static readonly string Root = Path.Combine(AppContext.BaseDirectory, "isolated-cache");'
$isolated = $normalized.Replace($needle.Replace("`r`n", "`n"), $replacement)
$generated = Join-Path $PSScriptRoot 'obj/production'
New-Item -ItemType Directory -Force -Path $generated | Out-Null
[IO.File]::WriteAllText((Join-Path $generated 'ProductionCache.cs'),$isolated)
Get-FileHash -LiteralPath $source -Algorithm SHA256 | Select-Object Hash
$songs = Get-Content -LiteralPath (Join-Path $repositoryRoot 'UntamedMusicPlayer/OnlineAPIs/CloudMusicAPI/Models/CloudOnlineSongInfo.cs') -Raw
$briefMarker = 'public sealed class DetailedCloudOnlineSongInfo'
$briefEnd = $songs.IndexOf($briefMarker, [StringComparison]::Ordinal)
if ($briefEnd -lt 0) { throw 'Production song type changed; review the serialization test extraction.' }
[IO.File]::WriteAllText((Join-Path $generated 'ProductionBriefSong.cs'),$songs.Substring(0,$briefEnd))
$brief = Get-Content -LiteralPath (Join-Path $generated 'ProductionBriefSong.cs') -Raw
$brief = $brief -replace '(?m)^using System\.Runtime\.InteropServices\.WindowsRuntime;\r?\n', ''
$brief = $brief -replace '(?m)^using UntamedMusicPlayer\.Models;\r?\n', ''
$brief = $brief -replace '(?m)^using Windows\.Storage\.Streams;\r?\n', ''
[IO.File]::WriteAllText((Join-Path $generated 'ProductionBriefSong.cs'),$brief)
$client = Get-Content -LiteralPath (Join-Path $repositoryRoot 'UntamedMusicPlayer/OnlineAPIs/Aggregator/AggregatorClient.cs') -Raw
$urlStart = $client.IndexOf('    public static string GetSubsonicCoverUrl', [StringComparison]::Ordinal)
$lyricsStart = $client.IndexOf('    public async Task<string> GetLyricsBySongIdAsync', [StringComparison]::Ordinal)
$buildStart = $client.IndexOf('    private static string BuildSubsonicUrl', [StringComparison]::Ordinal)
$urlEnd = $client.IndexOf('    private async Task<List<AggregatorSong>> SearchSubsonicAsync', [StringComparison]::Ordinal)
$normalizeStart = $client.IndexOf('    private static Uri Normalize', [StringComparison]::Ordinal)
$normalizeEnd = $client.IndexOf('    /// <summary>', $normalizeStart, [StringComparison]::Ordinal)
if ($urlStart -lt 0 -or $lyricsStart -le $urlStart -or $buildStart -le $lyricsStart -or $urlEnd -le $buildStart -or $normalizeStart -lt 0 -or $normalizeEnd -le $normalizeStart) { throw 'Production cover URL methods changed; review extraction.' }
$urlSource = "using System;`nnamespace UntamedMusicPlayer.OnlineAPIs.Aggregator;`npublic static class AggregatorClient`n{`n" + $client.Substring($urlStart,$lyricsStart-$urlStart) + $client.Substring($buildStart,$urlEnd-$buildStart) + $client.Substring($normalizeStart,$normalizeEnd-$normalizeStart) + "`n}`n"
[IO.File]::WriteAllText((Join-Path $generated 'ProductionCoverUrls.cs'),$urlSource)
