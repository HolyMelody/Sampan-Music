using System.Collections.Concurrent;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using UntamedMusicPlayer.Contracts.Models;
using UntamedMusicPlayer.OnlineAPIs.Aggregator;
using UntamedMusicPlayer.OnlineAPIs.CloudMusicAPI;

namespace UntamedMusicPlayer.Services;

/// <summary>
/// 歌词兜底: 本地读同名 .lrc, 在线按歌名+歌手去网易云拿 LRC.
/// 拿到就写回 CurrentSong.Lyric, 让现有歌词页与桌面歌词都能直接复用.
/// </summary>
public static class LyricFetcher
{
    private static readonly HttpClient _http = CreateClient();
    private static readonly ConcurrentDictionary<string, string> _cache = new();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36"
        );
        client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://music.163.com/");
        return client;
    }

    /// <summary>统一取词入口。在线歌曲只按线上元数据搜索，不把 URL 当成本地音频路径。</summary>
    public static async Task<string> FetchAsync(IDetailedSongInfoBase song)
    {
        var identity = song.IsOnline
            ? $"online:{song.Title}|{song.ArtistsStr}|{song.Duration.Ticks}"
            : $"local:{song.Path}";
        return await FetchForSongAsync(song, identity, CancellationToken.None);
    }

    public static Task<string> FetchForSongAsync(
        IDetailedSongInfoBase song, string stableIdentity, CancellationToken cancellationToken)
    {
        var cloud = song as BriefCloudOnlineSongInfo;
        return FetchForSongAsync(song.Title ?? "", song.ArtistsStr ?? "", song.Duration,
            song.IsOnline ? "" : song.Path ?? "", stableIdentity, song.IsOnline,
            cancellationToken,
            cloud is { SourceSlot: 0, ID: > 0 } ? cloud.ID : 0,
            cloud?.SourceSlot ?? 0,
            cloud?.AggregatorSongId ?? "");
    }

    public static async Task<string> FetchForSongAsync(
        string title,
        string artist,
        TimeSpan duration,
        string localPath,
        string? stableIdentity = null,
        bool isOnline = false,
        CancellationToken cancellationToken = default,
        long preferredProviderId = 0,
        byte providerSourceSlot = 0,
        string? providerSongId = null
    )
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return "";
        }
        var identity = string.IsNullOrWhiteSpace(stableIdentity)
            ? $"{title}|{artist}|{(int)duration.TotalSeconds}"
            : stableIdentity;
        var key = $"{(isOnline ? "online" : "local")}|{identity}";
        if (_cache.TryGetValue(key, out var cached))
        {
            return cached;
        }
        cancellationToken.ThrowIfCancellationRequested();
        var text = isOnline ? "" : ReadLocalLrc(localPath);
        if (string.IsNullOrWhiteSpace(text))
        {
            text = await FetchOnlineLyricsAsync(providerSourceSlot, providerSongId,
                preferredProviderId, cancellationToken,
                FetchSubsonicLyricsAsync,
                FetchNeteaseByIdAsync,
                token => FetchFromNeteaseAsync(title, artist, duration, token));
        }
        cancellationToken.ThrowIfCancellationRequested();
        // Do not cache misses. Network outages and ambiguous search results are
        // transient; caching an empty result made a later retry impossible.
        if (!string.IsNullOrWhiteSpace(text))
        {
            if (_cache.Count > 2048) _cache.Clear();
            _cache[key] = text;
        }
        return text;
    }

    internal static async Task<string> FetchOnlineLyricsAsync(
        byte sourceSlot,
        string? providerSongId,
        long preferredProviderId,
        CancellationToken cancellationToken,
        Func<byte, string, CancellationToken, Task<string>> fetchProviderLyrics,
        Func<long, CancellationToken, Task<string>> fetchNeteaseById,
        Func<CancellationToken, Task<string>> searchFallback)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (sourceSlot > 0 && !string.IsNullOrWhiteSpace(providerSongId))
        {
            try
            {
                var exact = await fetchProviderLyrics(sourceSlot, providerSongId, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (!string.IsNullOrWhiteSpace(exact)) return exact;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Provider lyric endpoints are optional. Try a conservative fallback.
            }
        }

        if (preferredProviderId > 0)
        {
            var byId = await fetchNeteaseById(preferredProviderId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(byId)) return byId;
        }

        return await searchFallback(cancellationToken);
    }

    private static async Task<string> FetchSubsonicLyricsAsync(
        byte sourceSlot, string providerSongId, CancellationToken cancellationToken)
    {
        var slots = UntamedMusicPlayer.App.GetService<SourceSlotService>();
        await slots.EnsureLoadedAsync();
        cancellationToken.ThrowIfCancellationRequested();
        var config = slots.Get(sourceSlot);
        return await UntamedMusicPlayer.App.GetService<AggregatorClient>()
            .GetLyricsBySongIdAsync(config.BaseUrl, config.UserName, config.Token,
                providerSongId, cancellationToken);
    }

    /// <summary>
    /// 本地音乐旁的同名 .lrc
    /// </summary>
    public static string ReadLocalLrc(string musicPath)
    {
        if (string.IsNullOrWhiteSpace(musicPath))
        {
            return "";
        }
        try
        {
            var candidate = Path.ChangeExtension(musicPath, ".lrc");
            if (!File.Exists(candidate))
            {
                return "";
            }
            return File.ReadAllText(candidate);
        }
        catch
        {
            return "";
        }
    }

    private static async Task<string> FetchFromNeteaseAsync(
        string title,
        string artist,
        TimeSpan duration,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var query = Uri.EscapeDataString($"{title} {artist}".Trim());
            var searchUrl =
                $"https://music.163.com/api/search/get/web?s={query}&type=1&limit=8&offset=0";
            using var searchDoc = JsonDocument.Parse(await _http.GetStringAsync(searchUrl, cancellationToken));
            var songs = searchDoc.RootElement
                .GetProperty("result")
                .GetProperty("songs");

            long bestId = 0;
            var bestScore = double.MaxValue;
            var normalizedTitle = Normalize(title);
            var requestedArtists = artist.Split([',', '，', '、', '/', '&', '＆'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(Normalize)
                .Where(value => value.Length > 0 && value is not "unknownartist" and not "未知艺术家")
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var maxDurationDifference = Math.Max(8, duration.TotalSeconds * 0.03);
            foreach (var item in songs.EnumerateArray())
            {
                var id = item.GetProperty("id").GetInt64();
                var name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var ms = item.TryGetProperty("duration", out var d) ? d.GetInt64() : 0;
                if (string.IsNullOrWhiteSpace(name)) continue;
                var candidateTitle = Normalize(name);
                if (candidateTitle.Length == 0 || normalizedTitle.Length == 0) continue;
                var titleSimilarity = Similarity(normalizedTitle, candidateTitle);
                if (titleSimilarity < 0.88) continue;

                var candidateArtists = item.TryGetProperty("artists", out var artists)
                    && artists.ValueKind == JsonValueKind.Array
                    ? artists.EnumerateArray()
                        .Select(value => value.TryGetProperty("name", out var artistName) ? Normalize(artistName.GetString() ?? "") : "")
                        .Where(value => value.Length > 0)
                        .ToArray()
                    : [];
                var artistMatched = requestedArtists.Length == 0
                    || candidateArtists.Any(candidate => requestedArtists.Any(requested =>
                        candidate == requested || candidate.Contains(requested, StringComparison.Ordinal)
                        || requested.Contains(candidate, StringComparison.Ordinal)));
                // Online fallback search is deliberately conservative: a plausible
                // title with a different artist often produces confident-looking,
                // but wrong, lyrics for covers and translated titles.
                if (!artistMatched) continue;

                var diff = ms > 0 && duration > TimeSpan.Zero
                    ? Math.Abs(ms / 1000.0 - duration.TotalSeconds)
                    : 0;
                if (ms > 0 && duration > TimeSpan.Zero && diff > maxDurationDifference) continue;
                var score = diff + (1 - titleSimilarity) * 40;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestId = id;
                }
            }
            if (bestId == 0)
            {
                return "";
            }

            var lyricUrl =
                $"https://music.163.com/api/song/lyric?id={bestId}&lv=1&kv=1&tv=-1";
            cancellationToken.ThrowIfCancellationRequested();
            using var lyricDoc = JsonDocument.Parse(await _http.GetStringAsync(lyricUrl, cancellationToken));
            var text = lyricDoc.RootElement.TryGetProperty("lrc", out var lrc)
                ? (lrc.TryGetProperty("lyric", out var value) ? value.GetString() ?? "" : "")
                : "";
            return text;
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            return "";
        }
    }

    private static async Task<string> FetchNeteaseByIdAsync(long songId, CancellationToken cancellationToken)
    {
        try
        {
            var lyricUrl = $"https://music.163.com/api/song/lyric?id={songId}&lv=1&kv=1&tv=-1";
            using var lyricDoc = JsonDocument.Parse(await _http.GetStringAsync(lyricUrl, cancellationToken));
            return lyricDoc.RootElement.TryGetProperty("lrc", out var lrc)
                && lrc.TryGetProperty("lyric", out var value)
                ? value.GetString() ?? ""
                : "";
        }
        catch (OperationCanceledException) { throw; }
        catch { return ""; }
    }

    private static string Normalize(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var builder = new StringBuilder(normalized.Length);
        foreach (var character in normalized)
            if (char.IsLetterOrDigit(character)) builder.Append(character);
        return builder.ToString();
    }

    private static double Similarity(string left, string right)
    {
        if (left == right) return 1;
        if (left.Length == 0 || right.Length == 0) return 0;
        // Length difference is a cheap rejection before the bounded edit-distance loop.
        if (Math.Abs(left.Length - right.Length) > Math.Max(left.Length, right.Length) * 0.12) return 0;
        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (var j = 0; j <= right.Length; j++) previous[j] = j;
        for (var i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= right.Length; j++)
            {
                var substitution = previous[j - 1] + (left[i - 1] == right[j - 1] ? 0 : 1);
                current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), substitution);
            }
            (previous, current) = (current, previous);
        }
        return 1 - (double)previous[right.Length] / Math.Max(left.Length, right.Length);
    }
}
