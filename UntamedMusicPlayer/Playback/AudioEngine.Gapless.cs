using UntamedMusicPlayer.Contracts.Models;
using ZLogger;

namespace UntamedMusicPlayer.Playback;

public sealed partial class AudioEngine
{
    internal readonly record struct GaplessTransition(long Id, double DurationSeconds, double ScheduledGapMilliseconds);
    private long _preloadRequestVersion;

    // File/network opening must never occupy the playback command thread or the render callback.
    internal async Task<bool> PreloadSongAsync(IDetailedSongInfoBase song, long transitionId, double boundaryGapSeconds)
    {
        var requestVersion = Interlocked.Increment(ref _preloadRequestVersion);
        var (path, online, _) = ResolvePlaybackSource(song);
        var exclusive = _state.IsExclusiveMode;
        var volume = _state.IsMute ? 0.0 : _state.Volume / 100.0;
        var speed = _state.Speed;
        var gainDb = GetNormalizationGainDb(song);
        await ExecuteOnPlaybackThreadAsync(() =>
        {
            if (requestVersion == Volatile.Read(ref _preloadRequestVersion)) NativeMethods.SetPreloadGeneration(transitionId);
        });
        if (_isDisposed || requestVersion != Volatile.Read(ref _preloadRequestVersion)) return false;
        return await Task.Run(() =>
        {
            if (_isDisposed || requestVersion != Volatile.Read(ref _preloadRequestVersion)) return false;
            try
            {
                return NativeMethods.PreloadSong(path, online, exclusive, volume, speed, transitionId, boundaryGapSeconds, gainDb, out _);
            }
            catch (Exception ex)
            {
                _logger.ZLogInformation(ex, $"下一首预载失败，沿用普通换歌路径");
                return false;
            }
        });
    }

    internal Task<GaplessTransition?> ConsumePreloadedTransitionAsync() =>
        ExecuteOnPlaybackThreadAsync<GaplessTransition?>(() =>
        {
            if (!NativeMethods.ConsumePreloadedTransition(out var id, out var duration, out var gap)) return null;
            _hasLoadedSong = true;
            InvalidateSeek();
            _lastAppliedSpeed = _state.Speed;
            _lastAppliedPitch = _state.PitchSemitones;
            // 预载流替换了原流：按当前设置把 EQ 与声场效果链重新挂到新流上，
            // 避免无缝切换后 managed 跟踪的效果状态与 native 链漂移。
            PushEqualizer();
            PushSoundField();
            LogOutputInfo();
            return new GaplessTransition(id, duration, gap);
        });

    internal void CancelPreload()
    {
        Interlocked.Increment(ref _preloadRequestVersion);
        // An online open may hold the engine mutex for its network timeout. Never wait
        // for that mutex on WinUI while invalidating a queue or clicking another song.
        _ = ExecuteOnPlaybackThreadAsync(NativeMethods.CancelPreload);
    }
}
