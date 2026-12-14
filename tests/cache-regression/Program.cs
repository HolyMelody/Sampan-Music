using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using MemoryPack;
using Microsoft.Win32.SafeHandles;
using UntamedMusicPlayer.OnlineAPIs.CloudMusicAPI;
using UntamedMusicPlayer.Services;

var root = Path.Combine(AppContext.BaseDirectory, "isolated-cache");
Directory.CreateDirectory(root);
var payload = CreateWave();
var counts = new ConcurrentDictionary<string, int>();
var listener = new TcpListener(IPAddress.Loopback, 0);
listener.Start();
var port = ((IPEndPoint)listener.LocalEndpoint).Port;
var rows = new List<object>();
using var serverCancel = new CancellationTokenSource();
var server = Task.Run(async () =>
{
    while (!serverCancel.IsCancellationRequested)
    {
        TcpClient client;
        try { client = await listener.AcceptTcpClientAsync(serverCancel.Token); }
        catch (OperationCanceledException) { break; }
        _ = Task.Run(async () =>
        {
            using (client)
            try
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                var request = await reader.ReadLineAsync() ?? "";
                var route = request.Split(' ').ElementAtOrDefault(1) ?? "/";
                for (string? line; !string.IsNullOrEmpty(line = await reader.ReadLineAsync());) { }
                counts.AddOrUpdate(route, 1, (_, n) => n + 1);
                var status = route.StartsWith("/error") ? "503 Unavailable" : route.StartsWith("/partial") ? "206 Partial Content" : "200 OK";
                var type = route.StartsWith("/html") ? "text/html"
                    : route.StartsWith("/mpeg") ? "audio/mpeg"
                    : route.StartsWith("/flac") ? "audio/flac"
                    : route.StartsWith("/ogg") ? "audio/ogg"
                    : route.StartsWith("/aac") ? "audio/aac"
                    : route.StartsWith("/octet") ? "application/octet-stream"
                    : "audio/wav";
                var size = route.StartsWith("/truncated") ? payload.Length * 2 : payload.Length;
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {size}\r\nConnection: close\r\n\r\n"));
                if (route.StartsWith("/slow"))
                {
                    await stream.WriteAsync(payload.AsMemory(0, 32768));
                    await Task.Delay(5000, serverCancel.Token);
                    await stream.WriteAsync(payload.AsMemory(32768));
                }
                else await stream.WriteAsync(payload);
            }
            catch (Exception) { }
        });
    }
});

var run = Guid.NewGuid().ToString("N");
BriefCloudOnlineSongInfo Song(string id) => new() { SourceSlot = 3, AggregatorSongId = "cache-regression-" + id + "-" + run, ID = 1 };
string Url(string route) => $"http://127.0.0.1:{port}{route}";
void Row(string test, bool pass, object detail) { rows.Add(new { test, pass, detail }); Console.WriteLine(JsonSerializer.Serialize(rows[^1])); }
async Task<bool> Wait(Func<bool> condition, int timeoutMs = 6000)
{
    var watch = Stopwatch.StartNew();
    while (watch.ElapsedMilliseconds < timeoutMs) { if (condition()) return true; await Task.Delay(10); }
    return condition();
}
int Pending() { var gate = typeof(OnlinePlaybackCache).GetField("Gate", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!; lock(gate) return ((System.Collections.IDictionary)typeof(OnlinePlaybackCache).GetField("InProgress", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!).Count; }
byte[] CreateWave()
{
    const int rate = 48000, frames = 24000;
    using var stream = new MemoryStream();
    using var writer = new BinaryWriter(stream);
    writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + frames * 4);
    writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16); writer.Write((short)1); writer.Write((short)2);
    writer.Write(rate); writer.Write(rate * 4); writer.Write((short)4); writer.Write((short)16);
    writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(frames * 4);
    for (var frame = 0; frame < frames; frame++)
    {
        var sample = (short)(Math.Sin(2 * Math.PI * 440 * frame / rate) * 10000);
        writer.Write(sample); writer.Write(sample);
    }
    return stream.ToArray();
}
try
{
    const string fakeToken = "FAKE_CREDENTIAL_012345_TEST_ONLY";
    var transient = new BriefCloudOnlineSongInfo
    {
        SourceSlot = 4, ID = 8429, AggregatorSongId = "subsonic|stable-song-17", Title = "serialization fixture",
        IsPlayAvailable = true,
        Path = "https://fixture.invalid/stream?p=" + fakeToken,
        AggregatorCoverUrl = "https://fixture.invalid/rest/getCoverArt.view?u=fixture&p=" + fakeToken + "&id=opaque-cover-42&size=300",
    };
    bool ContainsFakeToken(byte[] bytes) => Encoding.UTF8.GetString(bytes).Contains(fakeToken, StringComparison.Ordinal)
        || Encoding.Unicode.GetString(bytes).Contains(fakeToken, StringComparison.Ordinal);
    var unsafeBytes = MemoryPackSerializer.Serialize(transient);
    var durableBytes = MemoryPackSerializer.Serialize(transient.CreatePersistentCopy());
    var durable = MemoryPackSerializer.Deserialize<BriefCloudOnlineSongInfo>(durableBytes)!;
    Row("production-memorypack-persistent-song-roundtrip", ContainsFakeToken(unsafeBytes) && !ContainsFakeToken(durableBytes)
        && durable.SourceSlot == 4 && durable.AggregatorSongId == "subsonic|stable-song-17" && durable.ID == 8429
        && durable.Path == "" && durable.AggregatorCoverUrl == "subsonic-cover:opaque-cover-42",
        new { fakeCredentialNegativeControlDetected = ContainsFakeToken(unsafeBytes), durableContainsCredential = ContainsFakeToken(durableBytes), durable.SourceSlot, durable.AggregatorSongId, coverReference = durable.AggregatorCoverUrl, pathEmpty = durable.Path == "", bytes = durableBytes.Length });
    var hostileCover = new BriefCloudOnlineSongInfo
    {
        SourceSlot = 4, ID = 8429, AggregatorSongId = "subsonic|stable-song-17", Title = "hostile cover fixture",
        Path = "https://fixture.invalid/stream", AggregatorCoverUrl = "https://fixture.invalid/rest/getCoverArt.view?id=opaque%26p%3D" + fakeToken,
    }.CreatePersistentCopy();
    Row("hostile-cover-id-does-not-persist-query-secret", hostileCover.AggregatorCoverUrl == ""
        && hostileCover.AggregatorSongId == "subsonic|stable-song-17" && hostileCover.Path == "",
        new { coverReferenceOmitted = hostileCover.AggregatorCoverUrl == "", songIdentityPreserved = hostileCover.AggregatorSongId == "subsonic|stable-song-17", pathEmpty = hostileCover.Path == "" });
    var forgedReference = new BriefCloudOnlineSongInfo
    {
        SourceSlot = 4, ID = 8429, AggregatorSongId = "subsonic|stable-song-17", AggregatorCoverUrl = "subsonic-cover:opaque&p=" + fakeToken,
    }.CreatePersistentCopy();
    Row("forged-opaque-reference-revalidated", forgedReference.AggregatorCoverUrl == "" && forgedReference.AggregatorSongId == "subsonic|stable-song-17",
        new { unsafeReferenceOmitted = forgedReference.AggregatorCoverUrl == "", songIdentityPreserved = forgedReference.AggregatorSongId == "subsonic|stable-song-17" });
    const string newFakeToken = "REPLACEMENT_FAKE_CREDENTIAL";
    var restoredCoverUrl = UntamedMusicPlayer.OnlineAPIs.Aggregator.AggregatorClient.GetSubsonicCoverUrl("https://fixture.invalid/root", "current-user", newFakeToken,
        durable.AggregatorCoverUrl["subsonic-cover:".Length..]);
    Row("production-cover-url-current-credentials", restoredCoverUrl.Contains("p=" + newFakeToken, StringComparison.Ordinal)
        && !restoredCoverUrl.Contains(fakeToken, StringComparison.Ordinal) && restoredCoverUrl.Contains("id=opaque-cover-42", StringComparison.Ordinal)
        && restoredCoverUrl.StartsWith("https://fixture.invalid/root/rest/getCoverArt.view?", StringComparison.Ordinal),
        new { currentCredentialUsed = restoredCoverUrl.Contains("p=" + newFakeToken, StringComparison.Ordinal), oldCredentialAbsent = !restoredCoverUrl.Contains(fakeToken, StringComparison.Ordinal), opaqueCoverRestored = restoredCoverUrl.Contains("id=opaque-cover-42", StringComparison.Ordinal) });
    var song = Song("complete");
    await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => Task.Run(() => OnlinePlaybackCache.Prefetch(song, Url("/complete"), 1))));
    var complete = await Wait(() => Pending() == 0);
    var hit = OnlinePlaybackCache.TryGetCachedPath(song, 1, out var path);
    var bassInitialized = hit && Native.BASS_Init(0, 44100, 0, IntPtr.Zero, IntPtr.Zero);
    var bassHandle = bassInitialized ? Native.BASS_StreamCreateFile(false, path, 0, 0, 0x80000000 | 0x100 | 0x200000) : 0;
    var bassLoadsCacheHit = bassHandle != 0;
    if (bassHandle != 0) Native.BASS_StreamFree(bassHandle);
    if (bassInitialized) Native.BASS_Free();
    Row("complete-concurrent-dedup-and-bass-decode-open", complete && hit && counts.GetValueOrDefault("/complete") == 1 && File.ReadAllBytes(path).SequenceEqual(payload) && Path.GetExtension(path) == ".wav" && bassLoadsCacheHit, new { requests = counts.GetValueOrDefault("/complete"), complete, hit, extension = Path.GetExtension(path), bassInitialized, bassLoadsCacheHit, bytes = hit ? new FileInfo(path).Length : 0, noPlayback = true });
    var staleDuplicate = Path.ChangeExtension(path, ".mp3");
    File.WriteAllBytes(staleDuplicate, payload);
    File.SetLastWriteTimeUtc(staleDuplicate, DateTime.UtcNow.AddDays(-1));
    var duplicateCleaned = OnlinePlaybackCache.TryGetCachedPath(song, 1, out var cleanedPath) && cleanedPath == path && !File.Exists(staleDuplicate);
    Row("duplicate-extension-cleanup", duplicateCleaned, new { selectedExtension = Path.GetExtension(cleanedPath), staleDuplicateRemoved = !File.Exists(staleDuplicate) });
    song.Path = Url("/new-signed-url.mp3");
    OnlinePlaybackCache.Prefetch(song, song.Path, 1);
    await Task.Delay(100);
    Row("same-id-new-url-hit", OnlinePlaybackCache.TryGetCachedPath(song, 1, out var secondPath) && secondPath == path && !counts.ContainsKey("/new-signed-url.mp3"), new { pathStable = secondPath == path, newNetworkRequests = counts.GetValueOrDefault("/new-signed-url.mp3") });
    Row("quality-isolation", !OnlinePlaybackCache.TryGetCachedPath(song, 2, out _), new { requestedQuality = 2 });
    foreach (var (route, expectedExtension) in new[] { ("mpeg", ".mp3"), ("flac", ".flac"), ("ogg", ".ogg"), ("aac", ".aac"), ("octet", ".audio") })
    {
        var typed = Song("type-" + route);
        OnlinePlaybackCache.Prefetch(typed, Url("/" + route), 1);
        await Wait(() => Pending() == 0);
        var extensionPass = OnlinePlaybackCache.TryGetCachedPath(typed, 1, out var typedPath) && Path.GetExtension(typedPath) == expectedExtension;
        Row("content-type-extension-" + route, extensionPass, new { expectedExtension, actualExtension = extensionPass ? Path.GetExtension(typedPath) : "missing" });
    }

    foreach (var route in new[] { "error", "html", "truncated", "partial" })
    {
        var failed = Song(route);
        OnlinePlaybackCache.Prefetch(failed, Url("/" + route), 1);
        await Wait(() => Pending() == 0);
        Row(route + "-not-cached", !OnlinePlaybackCache.TryGetCachedPath(failed, 1, out _) && !Directory.EnumerateFiles(root, "*.part").Any(), new { requests = counts.GetValueOrDefault("/" + route), partialFiles = Directory.EnumerateFiles(root, "*.part").Count() });
    }
    var slow = Song("cancel");
    OnlinePlaybackCache.Prefetch(slow, Url("/slow"), 1);
    await Wait(() => Directory.EnumerateFiles(root, "*.part").Any());
    var beforeCancel = !OnlinePlaybackCache.TryGetCachedPath(slow, 1, out _);
    var cancelWatch = Stopwatch.StartNew();
    OnlinePlaybackCache.CancelPending();
    var stopped = await Wait(() => Pending() == 0, 2000);
    Row("cancel-slow-incomplete", beforeCancel && stopped && !OnlinePlaybackCache.TryGetCachedPath(slow, 1, out _) && !Directory.EnumerateFiles(root, "*.part").Any(), new { stopped, cancelMilliseconds = cancelWatch.Elapsed.TotalMilliseconds, partialFiles = Directory.EnumerateFiles(root, "*.part").Count() });
    OnlinePlaybackCache.Prefetch(slow, Url("/recovered"), 1);
    await Wait(() => Pending() == 0);
    Row("failure-and-cancel-recovery", OnlinePlaybackCache.TryGetCachedPath(slow, 1, out _), new { requests = counts.GetValueOrDefault("/recovered") });

    var missingId = new BriefCloudOnlineSongInfo { SourceSlot = 3, ID = 0, AggregatorSongId = "" };
    OnlinePlaybackCache.Prefetch(missingId, Url("/missing-id"), 1);
    await Task.Delay(50);
    Row("missing-identity-skipped", !OnlinePlaybackCache.TryGetCachedPath(missingId, 1, out _) && !counts.ContainsKey("/missing-id"), new { requests = counts.GetValueOrDefault("/missing-id") });

    var old = Path.Combine(root, "old-sparse.audio");
    using (var sparse = new FileStream(old, FileMode.Create, FileAccess.Write, FileShare.Read))
    {
        if (!Native.DeviceIoControl(sparse.SafeFileHandle, 0x900C4, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero)) throw new InvalidOperationException("Cannot create sparse capacity fixture: " + Marshal.GetLastWin32Error());
        sparse.SetLength(2L * 1024 * 1024 * 1024);
    }
    File.SetLastAccessTimeUtc(old, DateTime.UtcNow.AddDays(-30));
    var newest = Song("evict");
    OnlinePlaybackCache.Prefetch(newest, Url("/evict"), 1);
    await Wait(() => Pending() == 0);
    var total = Directory.EnumerateFiles(root, "*.audio").Sum(x => new FileInfo(x).Length);
    Row("two-gib-lru-eviction", !File.Exists(old) && total <= 2L * 1024 * 1024 * 1024 && OnlinePlaybackCache.TryGetCachedPath(newest, 1, out _), new { oldRemoved = !File.Exists(old), totalBytes = total, configuredLimitBytes = 2L * 1024 * 1024 * 1024, sparseFixture = true });

    OnlinePlaybackCache.Configure(false, 256L * 1024 * 1024);
    var disabled = Song("disabled");
    OnlinePlaybackCache.Prefetch(disabled, Url("/disabled"), 1);
    await Task.Delay(100);
    Row("disabled-fill-keeps-existing-hits", !counts.ContainsKey("/disabled")
        && OnlinePlaybackCache.TryGetCachedPath(newest, 1, out _),
        new { downloads = counts.GetValueOrDefault("/disabled"), existingHit = OnlinePlaybackCache.TryGetCachedPath(newest, 1, out _) });
    var usage = await OnlinePlaybackCache.GetUsageAsync();
    var files = Directory.EnumerateFiles(root).Where(file => !file.EndsWith(".part", StringComparison.OrdinalIgnoreCase)).ToArray();
    Row("usage-matches-completed-files", usage.CompletedFiles == files.Length
        && usage.CompletedBytes == files.Sum(file => new FileInfo(file).Length) && usage.PendingDownloads == 0,
        new { usage.CompletedFiles, usage.CompletedBytes, usage.PendingDownloads });

    OnlinePlaybackCache.Invalidate(newest, 2);
    var correctQualityKept = OnlinePlaybackCache.TryGetCachedPath(newest, 1, out _);
    OnlinePlaybackCache.Invalidate(newest, 1);
    Row("invalidate-quality-isolated", correctQualityKept && !OnlinePlaybackCache.TryGetCachedPath(newest, 1, out _), new { correctQualityKept });
    OnlinePlaybackCache.Configure(true, 256L * 1024 * 1024);
    for (var index = 0; index < 4; index++)
        OnlinePlaybackCache.Prefetch(Song("bounded-" + index), Url("/slow-bounded-" + index), 1);
    await Wait(() => counts.Count(pair => pair.Key.StartsWith("/slow-bounded-")) >= 2);
    await Task.Delay(100);
    var activeRequests = counts.Count(pair => pair.Key.StartsWith("/slow-bounded-"));
    Row("two-active-download-limit", activeRequests == 2 && Pending() == 4, new { activeRequests, pending = Pending() });
    var cleared = await OnlinePlaybackCache.ClearAsync();
    var clearStopped = await Wait(() => Pending() == 0, 2000);
    var afterClear = await OnlinePlaybackCache.GetUsageAsync();
    Row("clear-cancels-without-late-publish", clearStopped && afterClear.CompletedFiles == 0
        && !Directory.EnumerateFiles(root, "*.part").Any(),
        new { clearStopped, afterClear.CompletedFiles, downloadsAtClear = cleared.PendingDownloads });
    OnlinePlaybackCache.Prefetch(Song("after-clear"), Url("/after-clear"), 1);
    await Wait(() => Pending() == 0);
    Row("download-recovers-after-clear", OnlinePlaybackCache.TryGetCachedPath(Song("after-clear"), 1, out _), new { requests = counts.GetValueOrDefault("/after-clear") });
}
finally
{
    OnlinePlaybackCache.CancelPending();
    serverCancel.Cancel(); listener.Stop(); await server;
    File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "results.json"), JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, sourceIsolation = "Only Root declaration replaced; all cache logic copied unchanged from production source.", rows }, new JsonSerializerOptions { WriteIndented = true }));
}
return rows.All(x => (bool)x.GetType().GetProperty("pass")!.GetValue(x)!) ? 0 : 1;
static class Native
{
    [DllImport("bass.dll", EntryPoint = "BASS_Init")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool BASS_Init(int device, uint frequency, uint flags, IntPtr window, IntPtr guid);
    [DllImport("bass.dll", EntryPoint = "BASS_Free")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool BASS_Free();
    [DllImport("bass.dll", EntryPoint = "BASS_StreamCreateFile", CharSet = CharSet.Unicode)]
    internal static extern uint BASS_StreamCreateFile([MarshalAs(UnmanagedType.Bool)] bool memory, string file, ulong offset, ulong length, uint flags);
    [DllImport("bass.dll", EntryPoint = "BASS_StreamFree")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool BASS_StreamFree(uint handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr input, uint inputSize, IntPtr output, uint outputSize, out uint bytes, IntPtr overlapped);
}
