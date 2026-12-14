using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using UntamedMusicPlayer.Contracts.Models;
using UntamedMusicPlayer.OnlineAPIs.CloudMusicAPI;
using ZLogger;

namespace UntamedMusicPlayer.Services;

/// <summary>
/// Bounded local cache for successfully downloaded online playback streams.
/// Cache identity is provider/song identity plus quality level; expiring stream URLs and credentials are never persisted.
/// </summary>
public static class OnlinePlaybackCache
{
    private const long MaxCacheBytes = 2L * 1024 * 1024 * 1024;
    private const long MinimumValidBytes = 16 * 1024;
    private static readonly ILogger Logger = LoggingService.CreateLogger(nameof(OnlinePlaybackCache));
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        AllowAutoRedirect = true,
    }) { Timeout = TimeSpan.FromMinutes(3) };
    private static readonly object Gate = new();
    private static readonly Dictionary<string, CancellationTokenSource> InProgress = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UntamedMusicPlayer", "OnlineCache");

    public static bool TryGetCachedPath(IBriefSongInfoBase song, int qualityLevel, out string path)
    {
        path = string.Empty;
        if (song is not IBriefOnlineSongInfo online) return false;
        var key = GetKeyPath(online, qualityLevel);
        if (key is null) return false;
        try
        {
            lock (Gate)
            {
                FileInfo[] candidates = Directory.Exists(Root)
                    ? Directory.EnumerateFiles(Root, Path.GetFileName(key) + ".*")
                        .Where(file => !file.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                        .Select(file => new FileInfo(file))
                        .Where(info => info.Length >= MinimumValidBytes)
                        .OrderByDescending(info => info.LastWriteTimeUtc)
                        .ToArray()
                    : Array.Empty<FileInfo>();
                if (candidates.Length == 0) return false;
                path = candidates[0].FullName;
                foreach (var duplicate in candidates.Skip(1))
                    try { duplicate.Delete(); } catch { }
                try { candidates[0].LastAccessTimeUtc = DateTime.UtcNow; } catch { }
                return true;
            }
        }
        catch { return false; }
    }

    /// <summary>Starts a best-effort background fill. Playback continues directly from the source URL.
    /// A temporary file becomes visible only after a complete, successful response.</summary>
    public static void Prefetch(IBriefSongInfoBase song, string streamUrl, int qualityLevel)
    {
        if (song is not IBriefOnlineSongInfo online || string.IsNullOrWhiteSpace(streamUrl)) return;
        var keyPath = GetKeyPath(online, qualityLevel);
        if (keyPath is null) return;
        var key = Path.GetFileName(keyPath);
        CancellationTokenSource cancellation;
        try
        {
            lock (Gate)
            {
                var alreadyCached = Directory.Exists(Root)
                    && Directory.EnumerateFiles(Root, key + ".*")
                        .Where(file => !file.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                        .Any(file => new FileInfo(file).Length >= MinimumValidBytes);
                if (InProgress.ContainsKey(key) || alreadyCached) return;
                cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                InProgress.Add(key, cancellation);
            }
        }
        catch (Exception ex)
        {
            Logger.ZLogDebug($"在线歌曲缓存不可用: {song.Title}, reason={ex.GetType().Name}");
            return;
        }
        _ = Task.Run(async () =>
        {
            var temp = Path.Combine(Root, key + ".part");
            try
            {
                Directory.CreateDirectory(Root);
                var token = cancellation.Token;
                using var response = await Http.GetAsync(streamUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.StatusCode == HttpStatusCode.PartialContent || response.Content.Headers.ContentRange is not null)
                    throw new InvalidDataException("A partial range response is not a complete cache entry.");
                var mediaType = response.Content.Headers.ContentType?.MediaType;
                if (mediaType is "text/html" or "application/json" or "text/plain") throw new InvalidDataException("Response is not an audio stream.");
                var extension = ExtensionFromContentType(mediaType);
                var target = keyPath + extension;
                var expectedBytes = response.Content.Headers.ContentLength;
                if (expectedBytes > MaxCacheBytes) throw new InvalidDataException("Online stream exceeds cache entry limit.");
                long total = 0;
                await using (var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
                await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, true))
                {
                    var buffer = new byte[128 * 1024];
                    while (true)
                    {
                        var read = await source.ReadAsync(buffer, token).ConfigureAwait(false);
                        if (read == 0) break;
                        total += read;
                        if (total > MaxCacheBytes) throw new InvalidDataException("Online stream exceeds cache entry limit.");
                        await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    }
                    await output.FlushAsync(token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                if (total < MinimumValidBytes) throw new InvalidDataException("Online stream response was incomplete.");
                if (expectedBytes.HasValue && total != expectedBytes.Value) throw new InvalidDataException("Online stream length did not match the response headers.");
                lock (Gate)
                {
                    token.ThrowIfCancellationRequested();
                    File.Move(temp, target, true);
                    foreach (var duplicate in Directory.EnumerateFiles(Root, key + ".*")
                                 .Where(file => !file.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                                     && !string.Equals(file, target, StringComparison.OrdinalIgnoreCase)))
                        try { File.Delete(duplicate); } catch { }
                    EvictIfNeeded();
                }
                Logger.ZLogInformation($"在线歌曲已缓存: {song.Title}, bytes={total}");
            }
            catch (Exception ex)
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                // Avoid writing stream URLs here: they may contain short-lived credentials.
                Logger.ZLogDebug($"在线歌曲缓存未完成: {song.Title}, reason={ex.GetType().Name}");
            }
            finally { lock (Gate) { InProgress.Remove(key); cancellation.Dispose(); } }
        });
    }

    public static void CancelPending()
    {
        lock (Gate)
            foreach (var cancellation in InProgress.Values) cancellation.Cancel();
    }

    private static string? GetKeyPath(IBriefOnlineSongInfo online, int qualityLevel)
    {
        var providerId = online.SourceSlot == 0
            ? (online.ID != 0 ? online.ID.ToString() : null)
            : online is BriefCloudOnlineSongInfo cloud && !string.IsNullOrWhiteSpace(cloud.AggregatorSongId)
                ? cloud.AggregatorSongId
                : online.ID != 0 ? online.ID.ToString() : null;
        if (string.IsNullOrWhiteSpace(providerId)) return null;
        var identity = online.SourceSlot == 0
            ? "builtin|" + providerId
            : "source|" + online.SourceSlot + "|" + providerId;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity + "|quality=" + Math.Clamp(qualityLevel, 0, 2))));
        return Path.Combine(Root, key);
    }

    private static string ExtensionFromContentType(string? mediaType) => mediaType?.ToLowerInvariant() switch
    {
        "audio/mpeg" or "audio/mp3" or "audio/mpeg3" => ".mp3",
        "audio/flac" or "audio/x-flac" => ".flac",
        "audio/wav" or "audio/x-wav" or "audio/wave" => ".wav",
        "audio/ogg" or "application/ogg" => ".ogg",
        "audio/aac" or "audio/aacp" => ".aac",
        _ => ".audio",
    };

    private static void EvictIfNeeded()
    {
        try
        {
            var files = new DirectoryInfo(Root).EnumerateFiles().Where(f => !f.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f.LastAccessTimeUtc).ToArray();
            var total = files.Sum(f => f.Length);
            foreach (var file in files)
            {
                if (total <= MaxCacheBytes) break;
                try { var length = file.Length; file.Delete(); total -= length; } catch { }
            }
        }
        catch (Exception ex) { Logger.ZLogDebug(ex, $"在线歌曲缓存清理失败"); }
    }
}
