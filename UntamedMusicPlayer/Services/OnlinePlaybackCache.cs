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
    private const int MaxDownloadAttempts = 3;
    /// <summary>整首下载的总时长上限；网络慢但一直在出数据时不该被一刀切掉</summary>
    private static readonly TimeSpan DownloadBudget = TimeSpan.FromMinutes(15);
    /// <summary>连续这么久收不到任何数据才算连接卡死，立刻换一条连接重试</summary>
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(45);
    private static readonly ILogger Logger = LoggingService.CreateLogger(nameof(OnlinePlaybackCache));
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        AllowAutoRedirect = true,
    }) { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly object Gate = new();
    private static readonly SemaphoreSlim DownloadSlots = new(2);
    private static readonly Dictionary<string, CancellationTokenSource> InProgress = new(StringComparer.OrdinalIgnoreCase);
    private static bool AutomaticCachingEnabled = true;
    private static long CapacityBytes = MaxCacheBytes;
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

    /// <summary>Checks whether the current quality has a complete local playback copy without touching LRU metadata.</summary>
    public static bool HasCachedFile(IBriefSongInfoBase song, int qualityLevel)
    {
        if (song is not IBriefOnlineSongInfo online) return false;
        var key = GetKeyPath(online, qualityLevel);
        if (key is null) return false;
        try
        {
            lock (Gate)
            {
                return Directory.Exists(Root)
                    && Directory.EnumerateFiles(Root, Path.GetFileName(key) + ".*")
                        .Where(file => !file.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                        .Any(file => new FileInfo(file).Length >= MinimumValidBytes);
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
                if (!AutomaticCachingEnabled) return;
                var alreadyCached = Directory.Exists(Root)
                    && Directory.EnumerateFiles(Root, key + ".*")
                        .Where(file => !file.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                        .Any(file => new FileInfo(file).Length >= MinimumValidBytes);
                if (InProgress.ContainsKey(key) || alreadyCached) return;
                cancellation = new CancellationTokenSource();
                InProgress.Add(key, cancellation);
            }
        }
        catch (Exception ex)
        {
            Logger.ZLogDebug($"在线歌曲缓存不可用: {online.Title}, reason={ex.GetType().Name}");
            return;
        }
        _ = RunFillAsync(online, streamUrl, keyPath, key, cancellation);
    }

    /// <summary>
    /// 等待当前曲目完整下载到本地缓存文件后返回缓存路径；下载失败、被取消或缓存被关闭时返回 null。
    /// 复用在途下载任务，避免对同一首歌重复发起请求。
    /// </summary>
    public static async Task<string?> EnsureCachedAsync(IBriefSongInfoBase song, string streamUrl, int qualityLevel)
    {
        if (song is not IBriefOnlineSongInfo online || string.IsNullOrWhiteSpace(streamUrl)) return null;
        var keyPath = GetKeyPath(online, qualityLevel);
        if (keyPath is null) return null;
        var key = Path.GetFileName(keyPath);
        if (TryGetCachedPath(song, qualityLevel, out var cached)) return cached;

        CancellationTokenSource? cancellation;
        lock (Gate)
        {
            if (!AutomaticCachingEnabled) return null;
            if (!InProgress.TryGetValue(key, out cancellation))
            {
                cancellation = new CancellationTokenSource();
                InProgress.Add(key, cancellation);
            }
        }

        return await RunFillAsync(online, streamUrl, keyPath, key, cancellation!).ConfigureAwait(false);
    }

    private static async Task<string?> RunFillAsync(IBriefOnlineSongInfo online, string streamUrl, string keyPath, string key, CancellationTokenSource cancellation)
    {
        var temp = Path.Combine(Root, key + ".part");
        var slotAcquired = false;
        try
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            budget.CancelAfter(DownloadBudget);
            var token = budget.Token;
            await DownloadSlots.WaitAsync(token).ConfigureAwait(false);
            slotAcquired = true;
            Directory.CreateDirectory(Root);
            long entryLimit;
            lock (Gate) entryLimit = Math.Min(MaxCacheBytes, CapacityBytes);

            for (var attempt = 1; ; attempt++)
            {
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                attemptCts.CancelAfter(StallTimeout);
                try
                {
                    using var response = await Http.GetAsync(streamUrl, HttpCompletionOption.ResponseHeadersRead, attemptCts.Token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    if (response.StatusCode == HttpStatusCode.PartialContent || response.Content.Headers.ContentRange is not null)
                        throw new InvalidDataException("A partial range response is not a complete cache entry.");
                    var mediaType = response.Content.Headers.ContentType?.MediaType;
                    if (mediaType is "text/html" or "application/json" or "text/plain") throw new InvalidDataException("Response is not an audio stream.");
                    var extension = ExtensionFromContentType(mediaType);
                    var target = keyPath + extension;
                    var expectedBytes = response.Content.Headers.ContentLength;
                    if (expectedBytes > entryLimit) throw new InvalidDataException("Online stream exceeds cache entry limit.");
                    long total = 0;
                    await using (var source = await response.Content.ReadAsStreamAsync(attemptCts.Token).ConfigureAwait(false))
                    await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, true))
                    {
                        var buffer = new byte[128 * 1024];
                        while (true)
                        {
                            var read = await source.ReadAsync(buffer, attemptCts.Token).ConfigureAwait(false);
                            if (read == 0) break;
                            // 只要还在出数据就续一次卡死计时，慢速链路也能把整首下完。
                            attemptCts.CancelAfter(StallTimeout);
                            total += read;
                            if (total > entryLimit) throw new InvalidDataException("Online stream exceeds cache entry limit.");
                            await output.WriteAsync(buffer.AsMemory(0, read), attemptCts.Token).ConfigureAwait(false);
                        }
                        await output.FlushAsync(attemptCts.Token).ConfigureAwait(false);
                    }
                    token.ThrowIfCancellationRequested();
                    if (total < MinimumValidBytes) throw new InvalidDataException("Online stream response was incomplete.");
                    if (expectedBytes.HasValue && total != expectedBytes.Value) throw new InvalidDataException("Online stream length did not match the response headers.");
                    lock (Gate)
                    {
                        token.ThrowIfCancellationRequested();
                        if (total > CapacityBytes) throw new InvalidDataException("Cache capacity was reduced during download.");
                        File.Move(temp, target, true);
                        foreach (var duplicate in Directory.EnumerateFiles(Root, key + ".*")
                                         .Where(file => !file.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                                             && !string.Equals(file, target, StringComparison.OrdinalIgnoreCase)))
                            try { File.Delete(duplicate); } catch { }
                        EvictIfNeeded();
                    }
                    Logger.ZLogInformation($"在线歌曲已缓存: {online.Title}, bytes={total}");
                    return target;
                }
                catch (Exception ex) when (!token.IsCancellationRequested && attempt < MaxDownloadAttempts)
                {
                    // 瞬时网络抖动（握手被断、连接超时、响应不完整）：换一条连接再试，不急着把歌判成失败。
                    try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                    Logger.ZLogDebug($"在线歌曲下载重试: {online.Title}, attempt={attempt}, reason={ex.GetType().Name}");
                    await Task.Delay(TimeSpan.FromSeconds(attempt * 2), token).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            // Avoid writing stream URLs here: they may contain short-lived credentials.
            Logger.ZLogDebug($"在线歌曲缓存未完成: {online.Title}, reason={ex.GetType().Name}");
            return null;
        }
        finally
        {
            if (slotAcquired) DownloadSlots.Release();
            lock (Gate) { InProgress.Remove(key); cancellation.Dispose(); }
        }
    }

    /// <summary>Automatic filling can be disabled without deleting or disabling existing cache hits.</summary>
    public static void Configure(bool automaticCachingEnabled, long capacityBytes)
    {
        lock (Gate)
        {
            AutomaticCachingEnabled = automaticCachingEnabled;
            CapacityBytes = Math.Clamp(capacityBytes, 256L * 1024 * 1024, 32L * 1024 * 1024 * 1024);
            if (!automaticCachingEnabled)
                foreach (var cancellation in InProgress.Values) cancellation.Cancel();
        }
        _ = Task.Run(() => { lock (Gate) EvictIfNeeded(); });
    }

    /// <summary>Removes an unusable cache entry so playback can resolve the online source again.</summary>
    public static void Invalidate(IBriefSongInfoBase song, int qualityLevel)
    {
        if (song is not IBriefOnlineSongInfo online || GetKeyPath(online, qualityLevel) is not { } keyPath) return;
        var key = Path.GetFileName(keyPath);
        lock (Gate)
        {
            if (InProgress.TryGetValue(key, out var cancellation)) cancellation.Cancel();
            try
            {
                if (!Directory.Exists(Root)) return;
                foreach (var file in Directory.EnumerateFiles(Root, key + ".*")
                             .Where(file => !file.EndsWith(".part", StringComparison.OrdinalIgnoreCase)))
                    try { File.Delete(file); } catch { }
            }
            catch (Exception ex) { Logger.ZLogDebug($"无法移除失效缓存: reason={ex.GetType().Name}"); }
        }
    }

    public readonly record struct CacheUsage(long CompletedBytes, int CompletedFiles, int PendingDownloads, int UnavailableFiles);

    /// <summary>Reads disk usage off the UI thread. Partial files never count as playable tracks.</summary>
    public static Task<CacheUsage> GetUsageAsync() => Task.Run(() =>
    {
        lock (Gate) return ReadUsageUnsafe();
    });

    /// <summary>Clears playback cache only; local music, downloads and playlists are never touched.</summary>
    public static Task<CacheUsage> ClearAsync() => Task.Run(() =>
    {
        lock (Gate)
        {
            foreach (var cancellation in InProgress.Values) cancellation.Cancel();
            try
            {
                if (Directory.Exists(Root))
                    foreach (var file in Directory.EnumerateFiles(Root))
                    {
                        // Active writers own their temporary file and remove it after cancellation.
                        if (file.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                            && InProgress.ContainsKey(Path.GetFileNameWithoutExtension(file))) continue;
                        try { File.Delete(file); } catch { }
                    }
            }
            catch (Exception ex) { Logger.ZLogDebug($"在线歌曲缓存清理未完成: reason={ex.GetType().Name}"); }
            return ReadUsageUnsafe();
        }
    });

    private static CacheUsage ReadUsageUnsafe()
    {
        long bytes = 0;
        var count = 0;
        var unavailable = 0;
        try
        {
            if (Directory.Exists(Root))
                foreach (var path in Directory.EnumerateFiles(Root))
                {
                    if (path.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) continue;
                    try { bytes += new FileInfo(path).Length; count++; }
                    catch { unavailable++; }
                }
        }
        catch { unavailable++; }
        return new(bytes, count, InProgress.Count, unavailable);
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
        Logger.ZLogDebug($"cachekey playback: type={online.GetType().Name} slot={online.SourceSlot} providerId={providerId} q={qualityLevel} key={key[..16]}");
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
                if (total <= CapacityBytes) break;
                try { var length = file.Length; file.Delete(); total -= length; } catch { }
            }
        }
        catch (Exception ex) { Logger.ZLogDebug(ex, $"在线歌曲缓存清理失败"); }
    }
}
