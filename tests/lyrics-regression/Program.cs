using System.Text.Json;
using LyricsRegression;
var checks = 0;
void Check(bool condition, string message) { checks++; if (!condition) throw new InvalidOperationException(message); }
using (var document = JsonDocument.Parse("{\"synced\":true,\"offset\":-125,\"line\":[{\"start\":1234.6,\"value\":\"first\\nsecond\"},{\"start\":\"bad\",\"value\":\"skip\"},{\"start\":4500,\"value\":\"third\"},{\"start\":6000}]}"))
{
    var lrc = ProductionLyrics.StructuredLyricsToLrc(document.RootElement);
    Check(lrc == "[offset:-125]\r\n[00:01.235]first second\r\n[00:04.500]third\r\n", "structured lyrics conversion, offset, multiline text, and malformed lines");
}
using (var document = JsonDocument.Parse("{\"synced\":false,\"line\":[{\"start\":1000,\"value\":\"unsynced\"}]}")) Check(ProductionLyrics.StructuredLyricsToLrc(document.RootElement) == "", "unsynced lyrics ignored");
using (var document = JsonDocument.Parse("{\"synced\":true}")) Check(ProductionLyrics.StructuredLyricsToLrc(document.RootElement) == "", "missing line array handled");
using (var document = JsonDocument.Parse("{\"duration\":240}")) Check(ProductionLyrics.GetDuration(document.RootElement) == TimeSpan.FromSeconds(240), "numeric duration is seconds");
using (var document = JsonDocument.Parse("{\"duration\":240000}")) Check(ProductionLyrics.GetDuration(document.RootElement) == TimeSpan.FromSeconds(240), "millisecond duration parsed");
using (var document = JsonDocument.Parse("{\"duration\":\"04:00\"}")) Check(ProductionLyrics.GetDuration(document.RootElement) == TimeSpan.FromSeconds(240), "clock duration parsed");
var order = new List<string>();
var exact = await ProductionLyrics.FetchOnlineLyricsAsync(2, "subsonic|track-7", 99, default,
    (slot, id, _) => { order.Add($"provider:{slot}:{id}"); return Task.FromResult("provider lyric"); },
    (id, _) => { order.Add($"netease-id:{id}"); return Task.FromResult("netease lyric"); },
    _ => { order.Add("search"); return Task.FromResult("search lyric"); });
Check(exact == "provider lyric" && order.SequenceEqual(["provider:2:subsonic|track-7"]), "provider song ID is preferred");
order.Clear();
var fallback = await ProductionLyrics.FetchOnlineLyricsAsync(2, "subsonic|track-7", 99, default,
    (_, _, _) => { order.Add("provider"); return Task.FromResult(""); },
    (id, _) => { order.Add($"netease-id:{id}"); return Task.FromResult("netease lyric"); },
    _ => { order.Add("search"); return Task.FromResult("search lyric"); });
Check(fallback == "netease lyric" && order.SequenceEqual(["provider", "netease-id:99"]), "empty provider result falls back to Netease ID");
order.Clear();
var searched = await ProductionLyrics.FetchOnlineLyricsAsync(2, "subsonic|track-7", 0, default,
    (_, _, _) => { order.Add("provider"); return Task.FromResult(""); },
    (_, _) => { order.Add("netease-id"); return Task.FromResult(""); },
    _ => { order.Add("search"); return Task.FromResult("searched lyric"); });
Check(searched == "searched lyric" && order.SequenceEqual(["provider", "search"]), "empty provider result falls back to search when no Netease ID exists");
order.Clear();
var builtIn = await ProductionLyrics.FetchOnlineLyricsAsync(0, null, 42, default,
    (_, _, _) => throw new InvalidOperationException("provider should not run"),
    (id, _) => { order.Add($"netease-id:{id}"); return Task.FromResult("by ID"); },
    _ => { order.Add("search"); return Task.FromResult("search"); });
Check(builtIn == "by ID" && order.SequenceEqual(["netease-id:42"]), "built-in provider song ID is preferred");
using var canceled = new CancellationTokenSource(); canceled.Cancel();
var called = false;
try {
    await ProductionLyrics.FetchOnlineLyricsAsync(2, "id", 42, canceled.Token,
        (_, _, _) => { called = true; return Task.FromResult(""); },
        (_, _) => { called = true; return Task.FromResult(""); },
        _ => { called = true; return Task.FromResult(""); });
    throw new InvalidOperationException("canceled request continued");
} catch (OperationCanceledException) { }
Check(!called, "pre-canceled request calls no provider");
Console.WriteLine($"Lyrics regression fixture passed ({checks} checks).");
