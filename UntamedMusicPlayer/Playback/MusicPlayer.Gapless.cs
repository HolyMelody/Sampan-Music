using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Dispatching;
using UntamedMusicPlayer.Contracts.Models;
using UntamedMusicPlayer.Models;
using UntamedMusicPlayer.Services;
using Windows.Media.Playback;
using ZLogger;

namespace UntamedMusicPlayer.Playback;

public sealed partial class MusicPlayer
{
    // Melody uses an epoch and an entry token to reject work admitted by an obsolete queue.
    // Here the epoch invalidates asynchronous metadata work; the token also guards native admission.
    private readonly DispatcherQueue? _gaplessDispatcher = DispatcherQueue.GetForCurrentThread();
    private ObservableCollection<IndexedPlayQueueSong>? _gaplessQueue;
    private long _gaplessEpoch;
    private long _gaplessNextToken;
    private bool _gaplessPreparing;
    private bool _gaplessApplyingTransition;
    private bool _gaplessDisposed;
    private int _positionUpdateRunning;
    private GaplessPlan? _gaplessPlan;
    private GaplessPlan? _retiredGaplessPlan;
    private long _gaplessAttemptedEpoch = -1;

    private sealed record GaplessPlan(long Epoch, long Token, long PlayRequestVersion, IndexedPlayQueueSong Entry,
        IDetailedSongInfoBase Song, DateTimeOffset PreloadedAt, bool SameAlbumAndDisc);

    public void RefreshNormalization()
    {
        // A prepared stream contains its own gain. Rebuild it after a setting change.
        InvalidateGapless();
        _audioEngine.RefreshNormalization();
    }

    private void RefreshGaplessPlayRequestVersion(long version)
    {
        if (_gaplessPlan is { } plan) _gaplessPlan = plan with { PlayRequestVersion = version };
        if (_retiredGaplessPlan is { } retired) _retiredGaplessPlan = retired with { PlayRequestVersion = version };
    }

    private void InitializeGapless()
    {
        State.PropertyChanged += OnGaplessStateChanged;
        _queueManager.PropertyChanged += OnGaplessQueueChanged;
        ObserveGaplessQueue();
    }

    private void DisposeGapless()
    {
        _gaplessDisposed = true;
        InvalidateGapless();
        State.PropertyChanged -= OnGaplessStateChanged;
        _queueManager.PropertyChanged -= OnGaplessQueueChanged;
        if (_gaplessQueue is not null) _gaplessQueue.CollectionChanged -= OnGaplessCollectionChanged;
    }

    private void ObserveGaplessQueue()
    {
        if (_gaplessQueue is not null) _gaplessQueue.CollectionChanged -= OnGaplessCollectionChanged;
        _gaplessQueue = _queueManager.CurrentQueue;
        _gaplessQueue.CollectionChanged += OnGaplessCollectionChanged;
        InvalidateGapless();
    }

    private void OnGaplessQueueChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayQueueManager.CurrentQueue)) ObserveGaplessQueue();
    }

    private void OnGaplessCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateGapless();

    private void OnGaplessStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_gaplessApplyingTransition) return;
        if (e.PropertyName is nameof(SharedPlaybackState.CurrentBriefSong)
            or nameof(SharedPlaybackState.PlayQueueIndex) or nameof(SharedPlaybackState.Speed)
            or nameof(SharedPlaybackState.PitchSemitones)
            or nameof(SharedPlaybackState.RepeatMode) or nameof(SharedPlaybackState.ShuffleMode))
            InvalidateGapless();
    }

    private void InvalidateGapless()
    {
        _gaplessEpoch++;
        // Native cancellation preserves a handoff already mixed into the render buffer.
        // Keep its metadata until consumed, even if a seek/setting change invalidated preloading.
        if (_gaplessPlan is not null) _retiredGaplessPlan = _gaplessPlan;
        _gaplessPlan = null;
        _audioEngine.CancelPreload();
    }

    private Task OnGaplessUiAsync(Func<Task> action)
    {
        var dispatcher = _gaplessDispatcher ?? Data.MainWindow?.DispatcherQueue;
        if (dispatcher is null || dispatcher.HasThreadAccess) return action();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcher.TryEnqueue(async () =>
        {
            try { await action(); completion.TrySetResult(); }
            catch (Exception ex) { completion.TrySetException(ex); }
        })) completion.TrySetResult();
        return completion.Task;
    }

    private async Task ConsumeGaplessTransitionAsync()
    {
        var transition = await _audioEngine.ConsumePreloadedTransitionAsync();
        if (transition is not { } value) return;
        await OnGaplessUiAsync(async () =>
        {
            var plan = _gaplessPlan?.Token == value.Id ? _gaplessPlan : _retiredGaplessPlan;
            if (_gaplessDisposed || plan is null || plan.Token != value.Id
                || plan.PlayRequestVersion != Volatile.Read(ref _playRequestVersion))
            {
                if (_gaplessPlan?.Token == value.Id) _gaplessPlan = null;
                if (_retiredGaplessPlan?.Token == value.Id) _retiredGaplessPlan = null;
                return;
            }
            var queue = _queueManager.CurrentQueue;
            var index = queue.IndexOf(plan.Entry);
            if (index < 0)
            {
                // The native render queue has already promoted this stream. Keep UI and
                // SMTC aligned with audible audio even if the queue entry was removed in
                // the dispatch delay; retain the nearest prior queue position so natural
                // end advances to the item that now follows the removed slot.
                index = queue.Count == 0 ? 0 : Math.Clamp(State.PlayQueueIndex, 0, queue.Count - 1);
                _logger.ZLogInformation($"预载歌曲已从播放队列移除；继续已切换音频并同步状态: token={value.Id}");
            }
            _gaplessApplyingTransition = true;
            try
            {
                State.CurrentBriefSong = plan.Entry.Song;
                State.CurrentSong = plan.Song;
                State.PlayQueueIndex = index;
                State.CurrentPlayingTime = TimeSpan.Zero;
                State.TotalPlayingTime = TimeSpan.FromSeconds(value.DurationSeconds);
                _retriedOnlinePath = "";
                _failedCount = 0;
                App.GetService<RecentPlayService>().Record(plan.Entry.Song);
                _lyricManager.GetSongLyric();
                _smtcManager.UpdateMediaInfo();
                _logger.ZLogInformation($"无缝切换: token={value.Id}, preloadUtc={plan.PreloadedAt:O}, observedUtc={DateTimeOffset.UtcNow:O}, scheduledPcmGapMs={value.ScheduledGapMilliseconds:F3}, sameAlbumAndDisc={plan.SameAlbumAndDisc}; observedUtc 为界面轮询时刻，实际输出间隙需录音测量");
                _gaplessPlan = null;
                _retiredGaplessPlan = null;
                _gaplessEpoch++;
            }
            finally { _gaplessApplyingTransition = false; }
            // Audio has already switched on the render timeline; artwork must not delay it.
            await _smtcManager.SetCoverImageAndUpdateAsync();
        });
    }

    private Task ScheduleGaplessPreparationAsync() => OnGaplessUiAsync(() =>
    {
        if (_gaplessDisposed || _gaplessPreparing || _gaplessPlan is not null
            || _gaplessAttemptedEpoch == _gaplessEpoch || State.CurrentSong is null
            || State.PlayState != MediaPlaybackState.Playing || State.RepeatMode == RepeatState.RepeatOne)
            return Task.CompletedTask;
        var total = State.TotalPlayingTime.TotalSeconds;
        var remaining = total - State.CurrentPlayingTime.TotalSeconds;
        if (total <= 0 || remaining <= 0 || remaining > Math.Min(20, Math.Max(2, total * .2)))
            return Task.CompletedTask;
        var (nextIndex, isLast) = _queueManager.GetNextSongIndex();
        if (isLast || nextIndex < 0 || nextIndex >= _queueManager.CurrentQueue.Count) return Task.CompletedTask;
        var next = _queueManager.CurrentQueue[nextIndex];
        if (!next.Song.IsPlayAvailable) return Task.CompletedTask;
        _gaplessPreparing = true;
        _gaplessAttemptedEpoch = _gaplessEpoch;
        _ = PrepareGaplessAsync(next, State.CurrentSong, _gaplessEpoch);
        return Task.CompletedTask;
    });

    private async Task PrepareGaplessAsync(IndexedPlayQueueSong next, IDetailedSongInfoBase current, long epoch)
    {
        try
        {
            // Detailed metadata includes WinUI cover objects, so create it on the UI thread.
            var song = await IDetailedSongInfoBase.CreateDetailedSongInfoAsync(next.Song);
            var sameAlbum = await Task.Run(() => SameAlbumAndDisc(current, song));
            if (_gaplessDisposed || epoch != _gaplessEpoch || !song.IsPlayAvailable) return;
            var token = Interlocked.Increment(ref _gaplessNextToken);
            var started = DateTimeOffset.UtcNow;
            var plan = new GaplessPlan(epoch, token, Volatile.Read(ref _playRequestVersion), next, song, started, sameAlbum);
            _gaplessPlan = plan;
            var gap = sameAlbum ? 0 : Settings.AlbumBoundaryGapSeconds;
            var ready = await _audioEngine.PreloadSongAsync(song, token, gap);
            if (_gaplessDisposed || epoch != _gaplessEpoch)
            {
                // No newer preparation starts while this one is in flight.
                _audioEngine.CancelPreload();
                return;
            }
            if (!ready) _gaplessPlan = null;
            _logger.ZLogInformation($"下一首预载: token={token}, startUtc={started:O}, readyUtc={DateTimeOffset.UtcNow:O}, ready={ready}, sameAlbumAndDisc={sameAlbum}, boundaryGapSeconds={gap:F3}");
        }
        catch (Exception ex)
        {
            if (epoch == _gaplessEpoch) _gaplessPlan = null;
            _logger.ZLogInformation(ex, $"下一首预载不可用，曲终按现有路径换歌");
        }
        finally { _gaplessPreparing = false; }
    }

    private static bool SameAlbumAndDisc(IDetailedSongInfoBase current, IDetailedSongInfoBase next)
    {
        var album = current.Album?.Trim();
        if (string.IsNullOrWhiteSpace(album) || !string.Equals(album, next.Album?.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        // Remote models have no disc metadata; do not infer that two unknown discs match.
        if (current.IsOnline || next.IsOnline) return false;
        try
        {
            using var first = TagLib.File.Create(current.Path);
            using var second = TagLib.File.Create(next.Path);
            return Math.Max(1u, first.Tag.Disc) == Math.Max(1u, second.Tag.Disc);
        }
        catch { return false; }
    }
}
