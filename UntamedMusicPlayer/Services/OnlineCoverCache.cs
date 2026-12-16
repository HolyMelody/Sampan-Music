using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using UntamedMusicPlayer.OnlineAPIs.CloudMusicAPI;
using ZLogger;

namespace UntamedMusicPlayer.Services;

/// <summary>
/// Small disk cache for decoded online artwork. The cache key is derived from a
/// provider song identity; signed cover URLs and source credentials are never saved.
/// </summary>
public static class OnlineCoverCache
{
    private const int MaxEntryBytes = 12 * 1024 * 1024;
    private const long MaxCacheBytes = 128L * 1024 * 1024;
    private static readonly ILogger Logger = LoggingService.CreateLogger(nameof(OnlineCoverCache));
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UntamedMusicPlayer",
        "CoverCache"
    );

    public static async Task<byte[]?> TryGetAsync(
        BriefCloudOnlineSongInfo song,
        CancellationToken cancellationToken = default
    )
    {
        var key = GetKey(song);
        if (key is null) return null;
        try
        {
            var path = Path.Combine(Root, key + ".img");
            await using var source = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan
            );
            if (source.Length is <= 0 or > MaxEntryBytes) return null;
            using var memory = new MemoryStream((int)source.Length);
            var buffer = new byte[64 * 1024];
            while (true)
            {
                var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                if (memory.Length + read > MaxEntryBytes) return null;
                memory.Write(buffer, 0, read);
            }
            if (memory.Length == 0) return null;
            try { File.SetLastAccessTimeUtc(path, DateTime.UtcNow); } catch { }
            return memory.ToArray();
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            return null;
        }
    }

    public static async Task StoreAsync(
        BriefCloudOnlineSongInfo song,
        byte[] bytes,
        CancellationToken cancellationToken = default
    )
    {
        var key = GetKey(song);
        if (key is null || bytes.Length is <= 0 or > MaxEntryBytes) return;
        string? temporary = null;
        try
        {
            Directory.CreateDirectory(Root);
            temporary = Path.Combine(Root, key + "." + Guid.NewGuid().ToString("N") + ".part");
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken).ConfigureAwait(false);
            await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var destination = Path.Combine(Root, key + ".img");
                File.Move(temporary, destination, true);
                temporary = null;
                File.SetLastAccessTimeUtc(destination, DateTime.UtcNow);
                EvictUnsafe();
            }
            finally { Gate.Release(); }
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            // Artwork caching is optional and never blocks playback.
        }
        finally
        {
            try { if (temporary is not null && File.Exists(temporary)) File.Delete(temporary); } catch { }
        }
    }

    public static void Invalidate(BriefCloudOnlineSongInfo song)
    {
        var key = GetKey(song);
        if (key is null) return;
        try { File.Delete(Path.Combine(Root, key + ".img")); } catch { }
    }

    private static string? GetKey(BriefCloudOnlineSongInfo song)
    {
        string identity;
        if (song.SourceSlot == 0 && song.ID != 0)
        {
            identity = $"builtin|{song.ID}";
        }
        else if (song.SourceSlot is >= 1 and <= 5
            && !string.IsNullOrWhiteSpace(song.AggregatorSongId)
            && song.AggregatorSongId.Length <= 2048)
        {
            // Provider IDs remain stable when display metadata is edited or localized.
            // The configured source slot scopes identical raw IDs from other providers.
            identity = $"source|{song.SourceSlot}|{song.AggregatorSongId}";
        }
        else
        {
            return null;
        }
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        Logger.ZLogDebug($"cachekey cover: type={song.GetType().Name} slot={song.SourceSlot} identity={identity} key={key[..16]}");
        return key;
    }

    private static void EvictUnsafe()
    {
        try
        {
            var files = new DirectoryInfo(Root).EnumerateFiles("*.img")
                .OrderBy(file => file.LastAccessTimeUtc)
                .ToArray();
            var total = files.Sum(file => file.Length);
            foreach (var file in files)
            {
                if (total <= MaxCacheBytes) break;
                try
                {
                    var size = file.Length;
                    file.Delete();
                    total -= size;
                }
                catch { }
            }
        }
        catch { }
    }
}
