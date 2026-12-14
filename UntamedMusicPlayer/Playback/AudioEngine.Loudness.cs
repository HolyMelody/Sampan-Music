using System.Text.Json;
using System.Runtime.InteropServices;
using UntamedMusicPlayer.Models;
using UntamedMusicPlayer.Contracts.Models;
using ZLogger;

namespace UntamedMusicPlayer.Playback;

public sealed partial class AudioEngine
{
    private sealed record LoudnessEntry(double IntegratedLufs, double PeakDbfs, long Length, long LastWriteTicks);
    private readonly object _loudnessGate = new();
    private Dictionary<string, LoudnessEntry> _loudness = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _loudnessFailed = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _loudnessCancellation;
    private Task? _loudnessTask;
    private string LoudnessCachePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UntamedMusicPlayer", "loudness.json");

    private void InitializeLoudness()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LoudnessCachePath)!);
            if (File.Exists(LoudnessCachePath))
            {
                var loaded = JsonSerializer.Deserialize<Dictionary<string, LoudnessEntry>>(File.ReadAllText(LoudnessCachePath));
                if (loaded is not null) _loudness = new(loaded, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex) { _logger.ZLogWarning(ex, $"响度缓存读取失败"); }
        _loudnessCancellation = new CancellationTokenSource();
        var token = _loudnessCancellation.Token;
        _loudnessTask = Task.Factory.StartNew(() => LoudnessScanLoop(token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void ShutdownLoudness()
    {
        var cancellation = Interlocked.Exchange(ref _loudnessCancellation, null);
        if (cancellation is null) return;
        cancellation.Cancel();
        var task = _loudnessTask;
        _loudnessTask = null;
        // Native file/plugin opening may outlive shutdown. The worker still owns its
        // token wait handle until it exits; disposing it early can fault the worker.
        if (task is null || task.IsCompleted) cancellation.Dispose();
        else _ = task.ContinueWith(
            (_, state) => ((CancellationTokenSource)state!).Dispose(),
            cancellation, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void LoudnessScanLoop(CancellationToken token)
    {
        Thread.CurrentThread.Priority = ThreadPriority.Lowest;
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (!CanScanLoudness()) { token.WaitHandle.WaitOne(1000); continue; }
                foreach (var song in Data.MusicLibrary.Songs.ToArray())
                {
                    token.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(song.Path) || !File.Exists(song.Path)) continue;
                    var info = new FileInfo(song.Path);
                    var revision = $"{song.Path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
                    if (_loudnessFailed.Contains(revision)) continue;
                    lock (_loudnessGate)
                        if (_loudness.TryGetValue(song.Path, out var cached) && cached.Length == info.Length && cached.LastWriteTicks == info.LastWriteTimeUtc.Ticks) continue;
                    MeasureAndCache(song.Path, info, token);
                    token.WaitHandle.WaitOne(100);
                    if (!CanScanLoudness()) break;
                }
                token.WaitHandle.WaitOne(60000);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception ex) { _logger.ZLogWarning(ex, $"后台响度扫描失败"); token.WaitHandle.WaitOne(30000); }
        }
    }

    private void MeasureAndCache(string path, FileInfo info, CancellationToken token)
    {
        var context = NativeMethods.LoudnessOpen(path);
        if (context == 0) { _loudnessFailed.Add($"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}"); return; }
        try
        {
            int status;
            do
            {
                token.ThrowIfCancellationRequested();
                while (!CanScanLoudness()) { token.ThrowIfCancellationRequested(); token.WaitHandle.WaitOne(1000); }
                var before = ScanCpuTicks();
                status = NativeMethods.LoudnessRead(context);
                var cpuTicks = Math.Max(0, ScanCpuTicks() - before);
                // Keep the scanner below the measured +0.3% machine-CPU budget.
                // The previous theoretical 0.1% target measured +0.39% in the
                // standalone harness, so halve its duty cycle for headroom.
                var duty = Math.Min(0.01, 0.0005 * Environment.ProcessorCount);
                var delay = Math.Clamp((int)Math.Ceiling(cpuTicks / 10000.0 / duty), 5, 1000);
                token.WaitHandle.WaitOne(delay);
            } while (status == 0);
            if (NativeMethods.LoudnessResult(context, out var lufs, out var peak))
            {
                lock (_loudnessGate) _loudness[path] = new(lufs, peak, info.Length, info.LastWriteTimeUtc.Ticks);
                PersistLoudness();
                _logger.ZLogInformation($"响度扫描完成: 曲目数据已缓存, integrated={lufs:F2} LUFS, peak={peak:F2} dBTP");
            }
            else _loudnessFailed.Add($"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}");
        }
        finally { NativeMethods.LoudnessClose(context); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size; public uint Tick; }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(nint thread, ref long creation, ref long exit, ref long kernel, ref long user);
    private static long ScanCpuTicks()
    {
        long creation = 0, exit = 0, kernel = 0, user = 0;
        return GetThreadTimes(new nint(-2), ref creation, ref exit, ref kernel, ref user) ? kernel + user : 10000;
    }
    private bool CanScanLoudness()
    {
        if (_state.PlayState == Windows.Media.Playback.MediaPlaybackState.Playing || !Data.MusicLibrary.HasLoaded || Data.MusicLibrary.IsProgressRingActive) return false;
        var info = new LastInput { Size = 8 };
        return GetLastInputInfo(ref info) && unchecked((uint)Environment.TickCount - info.Tick) >= 30000;
    }

    private void PersistLoudness()
    {
        try
        {
            Dictionary<string, LoudnessEntry> snapshot; lock (_loudnessGate) snapshot = new(_loudness, StringComparer.OrdinalIgnoreCase);
            var temp = LoudnessCachePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(snapshot));
            File.Move(temp, LoudnessCachePath, true);
        }
        catch (Exception ex) { _logger.ZLogWarning(ex, $"响度缓存写入失败"); }
    }

    private void ApplyLoudnessForCurrentSong()
    {
        var song = _state.CurrentSong;
        NativeMethods.SetNormalizationGain(song is null ? 0 : GetNormalizationGainDb(song));
    }

    internal double GetNormalizationGainDb(IDetailedSongInfoBase song)
    {
        if (!Settings.IsLoudnessNormalizationEnabled || song.IsOnline) return 0;
        LoudnessEntry? entry = null;
        try
        {
            var info = new FileInfo(song.Path);
            lock (_loudnessGate) _loudness.TryGetValue(song.Path, out entry);
            if (entry is null || entry.Length != info.Length || entry.LastWriteTicks != info.LastWriteTimeUtc.Ticks || !double.IsFinite(entry.IntegratedLufs) || !double.IsFinite(entry.PeakDbfs)) return 0;
        }
        catch { return 0; }
        var gain = Math.Clamp(Settings.LoudnessTargetLufs - entry.IntegratedLufs, -60, 24);
        gain = Math.Min(gain, -1.0 - entry.PeakDbfs);
        return gain;
    }

    public void RefreshNormalization() => ExecuteOnPlaybackThreadAsync(ApplyLoudnessForCurrentSong);
}
