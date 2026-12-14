$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$aggregatorPath = Join-Path $repositoryRoot 'UntamedMusicPlayer/OnlineAPIs/Aggregator/AggregatorClient.cs'
$fetcherPath = Join-Path $repositoryRoot 'UntamedMusicPlayer/Services/LyricFetcher.cs'
$aggregator = Get-Content -LiteralPath $aggregatorPath -Raw
$fetcher = Get-Content -LiteralPath $fetcherPath -Raw
function Get-SourceSlice([string]$Source, [string]$Start, [string]$End) {
    $startIndex = $Source.IndexOf($Start, [StringComparison]::Ordinal)
    $endIndex = $Source.IndexOf($End, $startIndex, [StringComparison]::Ordinal)
    if ($startIndex -lt 0 -or $endIndex -le $startIndex) { throw "Production source marker changed: $Start" }
    return $Source.Substring($startIndex, $endIndex - $startIndex).Trim()
}
$structured = Get-SourceSlice $aggregator '    private static string StructuredLyricsToLrc(' '    private static string BuildSubsonicUrl('
$duration = Get-SourceSlice $aggregator '    private static TimeSpan GetDuration(' '    private static string? FindPlayUrl('
$getStringStart = $aggregator.IndexOf('    private static string? GetString(', [StringComparison]::Ordinal)
$getStringEnd = $aggregator.LastIndexOf('}', [StringComparison]::Ordinal)
if ($getStringStart -lt 0 -or $getStringEnd -le $getStringStart) { throw 'Production GetString method marker changed.' }
$getString = $aggregator.Substring($getStringStart, $getStringEnd - $getStringStart).Trim()
$online = Get-SourceSlice $fetcher '    internal static async Task<string> FetchOnlineLyricsAsync(' '    private static async Task<string> FetchSubsonicLyricsAsync('
$structured = $structured.Replace('private static string StructuredLyricsToLrc(', 'public static string StructuredLyricsToLrc(')
$duration = $duration.Replace('private static TimeSpan GetDuration(', 'public static TimeSpan GetDuration(')
$getString = $getString.Replace('private static string? GetString(', 'public static string? GetString(')
$online = $online.Replace('internal static async Task<string> FetchOnlineLyricsAsync(', 'public static async Task<string> FetchOnlineLyricsAsync(')
$generated = Join-Path $PSScriptRoot 'obj/production'
New-Item -ItemType Directory -Force -Path $generated | Out-Null
$source = @'
using System.Globalization;
using System.Text;
using System.Text.Json;
namespace LyricsRegression;
public static class ProductionLyrics
{
'@ + [Environment]::NewLine + $structured + [Environment]::NewLine + $duration + [Environment]::NewLine + $getString + [Environment]::NewLine + $online + [Environment]::NewLine + '}'
[IO.File]::WriteAllText((Join-Path $generated 'ProductionLyrics.cs'), $source)
Get-FileHash -LiteralPath $aggregatorPath, $fetcherPath -Algorithm SHA256 | Select-Object Path, Hash
