using ZLogger;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using UntamedMusicPlayer.Contracts.Models;
using UntamedMusicPlayer.Helpers;
using UntamedMusicPlayer.LyricRenderer;
using UntamedMusicPlayer.Messages;
using UntamedMusicPlayer.Models;
using UntamedMusicPlayer.OnlineAPIs.CloudMusicAPI;
using UntamedMusicPlayer.Services;
using Windows.ApplicationModel.ExtendedExecution;
using Windows.Media;
using Windows.Media.Playback;
using ZLinq;

namespace UntamedMusicPlayer.Playback;

public sealed partial class MusicPlayer : IDisposable
{
    private readonly ILogger _logger = LoggingService.CreateLogger<MusicPlayer>();
    private readonly AudioEngine _audioEngine;
    private readonly PlayQueueManager _queueManager;
    private readonly SMTCManager _smtcManager;
    private readonly LyricManager _lyricManager;

    /// <summary>
    /// 扩展执行会话，用于防止后台暂停
    /// </summary>
    private ExtendedExecutionSession? _extendedExecutionSession;

    /// <summary>
    /// 线程计时器
    /// </summary>
    private Timer? _positionUpdateTimer;

    /// <summary>
    /// 是否启用状态更新
    /// </summary>
    private bool _updatable = true;

    /// <summary>
    /// 播放失败计数
    /// </summary>
    private byte _failedCount = 0;
    private long _playRequestVersion;
    private long _handlingFailureVersion = -1;

    /// <summary>
    /// 已经为哪首在线歌曲重连过一次
    /// </summary>
    private string _retriedOnlinePath = "";

    /// <summary>
    /// 播放器共享状态
    /// </summary>
    public SharedPlaybackState State { get; set; }

    private readonly TaskCompletionSource _loadTcs = new();

    /// <summary>
    /// 等待加载完成
    /// </summary>
    /// <returns></returns>
    public Task WhenLoadedAsync() => _loadTcs.Task;

    /// <summary>
    /// 通知底部播放栏按钮状态变更事件
    /// </summary>
    public event Action<bool>? BarViewAvailabilityChanged;

    public MusicPlayer()
    {
        State = Data.PlayState = new();
        _audioEngine = new(State);
        _queueManager = Data.PlayQueueManager = new(State);
        _smtcManager = new(State);
        _lyricManager = Data.LyricManager = new(State);

        // 设置事件处理
        _audioEngine.PlaybackEnded += OnPlaybackEnded;
        _audioEngine.PlaybackFailed += OnPlaybackFailed;
        _queueManager.OnPlayQueueEmpty += ClearPlayQueue;
        _queueManager.OnCurrentSongRemoved += OnCurrentSongRemoved;
        _smtcManager.ButtonPressed += OnSMTCButtonPressed;
        _smtcManager.PlaybackPositionChangeRequested += OnSMTCPlaybackPositionChangeRequested;
        InitializeGapless();

        LoadStateAsync();
    }

    /// <summary>
    /// 均衡器设置变了，交给音频引擎推给原生
    /// </summary>
    public void RefreshEqualizer() => _audioEngine.RefreshEqualizer();
    public void RefreshSoundField() => _audioEngine.RefreshSoundField();

    public void RefreshCoverIfCurrent(DetailedCloudOnlineSongInfo song)
    {
        if (!ReferenceEquals(State.CurrentSong, song)) return;
        // 封面是异步到位的：播放栏和歌词页只监听 CurrentSong 换人，不监听对象内部字段，
        // 这里主动广播一次，迟到的在线封面才会立刻换上。
        State.NotifyCurrentSongChanged();
        _ = _smtcManager.SetCoverImageAndUpdateAsync();
    }

    /// <summary>
    /// 播放结束回调
    /// </summary>
    private async void OnPlaybackEnded()
    {
        try
        {
        if (_updatable)
        {
            // Native mix-time handoff owns the next stream once a preload is armed.
            if (_gaplessPlan is not null)
            {
                await ConsumeGaplessTransitionAsync();
                if (_gaplessPlan is null && State.PlayState == MediaPlaybackState.Playing) return;
            }
            if (State.RepeatMode == RepeatState.RepeatOne)
            {
                State.CurrentPlayingTime = TimeSpan.Zero;
                await _audioEngine.SetPositionAsync(0);
                await Play();
                _lyricManager.UpdateCurrentLyric();
                return;
            }
            PlayNextSong();
        }
        }
        catch (Exception ex)
        {
            _logger.ZLogWarning(ex, $"处理自然曲尾时发生错误");
            State.PlayState = MediaPlaybackState.Paused;
        }
    }

    /// <summary>
    /// 播放失败回调
    /// </summary>
    private void OnPlaybackFailed()
    {
        _ = HandleSongNotAvailableAsync(Volatile.Read(ref _playRequestVersion));
    }

    /// <summary>
    /// 播放不可用歌曲处理
    /// </summary>
    private async Task HandleSongNotAvailableAsync(long requestVersion, bool resumePlayback = true)
    {
        if (Interlocked.Exchange(ref _handlingFailureVersion, requestVersion) == requestVersion) return;
        try
        {
        var song = State.CurrentSong;
        if (song is null || requestVersion != Volatile.Read(ref _playRequestVersion)) return;
        // 在线歌曲先给一次重连机会: 直链过期就重新解析, 网络抖一下不该当成"文件坏了"
        var retryKey = GetOnlineRetryKey(State.CurrentBriefSong, song.Path);
        if (song.IsOnline && _retriedOnlinePath != retryKey)
        {
            _retriedOnlinePath = retryKey;
            if (State.CurrentBriefSong is BriefCloudOnlineSongInfo cloud)
            {
                cloud.Path = "";
                var refreshed = await IDetailedSongInfoBase.CreateDetailedSongInfoAsync(cloud);
                if (requestVersion != Volatile.Read(ref _playRequestVersion)) return;
                State.CurrentSong = refreshed;
            }
            if (await _audioEngine.LoadSongAsync())
            {
                if (requestVersion != Volatile.Read(ref _playRequestVersion)) return;
                _lyricManager.GetSongLyric();
                _smtcManager.SetButtonsEnabled(true, true, true, true);
                _smtcManager.UpdateMediaInfo();
                await _smtcManager.SetCoverImageAndUpdateAsync();
                if (requestVersion != Volatile.Read(ref _playRequestVersion)) return;
                if (resumePlayback) await Play();
                else State.PlayState = MediaPlaybackState.Paused;
                return;
            }
        }
        if (requestVersion != Volatile.Read(ref _playRequestVersion)) return;
        _logger.SongPlaybackError(song!.Title);
        if (RepeatState.RepeatOne == State.RepeatMode || song.IsOnline)
        {
            await Stop();
            return;
        }
        State.CurrentBriefSong?.IsPlayAvailable = false;
        _failedCount++;
        if (_failedCount >= 3)
        {
            _failedCount = 0;
            await Stop();
            return;
        }
        PlayNextSong();
        }
        catch (Exception ex)
        {
            _logger.ZLogWarning(ex, $"播放失败后的恢复操作异常");
            if (requestVersion == Volatile.Read(ref _playRequestVersion)) State.PlayState = MediaPlaybackState.Paused;
        }
        finally { Interlocked.CompareExchange(ref _handlingFailureVersion, -1, requestVersion); }
    }

    private static string GetOnlineRetryKey(IBriefSongInfoBase? brief, string path) =>
        brief is BriefCloudOnlineSongInfo cloud
            ? $"{cloud.SourceSlot}:{cloud.AggregatorSongId}:{cloud.ID}"
            : path;

    /// <summary>
    /// SMTC按钮按下回调
    /// </summary>
    /// <param name="button"></param>
    private void OnSMTCButtonPressed(SystemMediaTransportControlsButton button)
    {
        switch (button)
        {
            case SystemMediaTransportControlsButton.Play:
            case SystemMediaTransportControlsButton.Pause:
                PlayPauseUpdate();
                break;
            case SystemMediaTransportControlsButton.Previous:
                PlayPreviousSong();
                break;
            case SystemMediaTransportControlsButton.Next:
                PlayNextSong();
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// SMTC播放位置更改请求回调
    /// </summary>
    /// <param name="time"></param>
    private async void OnSMTCPlaybackPositionChangeRequested(TimeSpan time)
    {
        InvalidateGapless();
        if (time > State.TotalPlayingTime)
        {
            time = State.TotalPlayingTime;
        }
        State.CurrentPlayingTime = time;
        await _audioEngine.SetPositionAsync(time.TotalSeconds);
        _lyricManager.UpdateCurrentLyric();
    }

    /// <summary>
    /// 按歌曲信息播放歌曲
    /// </summary>
    /// <param name="info"></param>
    public void PlaySongByInfo(IBriefSongInfoBase info)
    {
        var index =
            _queueManager
                .CurrentQueue.AsValueEnumerable()
                .FirstOrDefault(song => song.Song == info)
                ?.Index
            ?? 0;
        PlaySongByIndex(index, false);
    }

    /// <summary>
    /// 按索引歌曲信息播放歌曲
    /// </summary>
    /// <param name="info"></param>
    public void PlaySongByIndexedInfo(IndexedPlayQueueSong info)
    {
        PlaySongByIndex(info.Index);
    }

    /// <summary>
    /// 按索引播放歌曲
    /// </summary>
    /// <param name="index"></param>
    /// <param name="shouldStop"></param>
    private async void PlaySongByIndex(int index, bool shouldStop = false)
    {
        InvalidateGapless();
        var requestVersion = Interlocked.Increment(ref _playRequestVersion);
        // 队列空或索引越界时什么都没法播, 直接返回, 不要往下走去解引用
        var queue = _queueManager.CurrentQueue;
        if (queue is null || queue.Count == 0)
        {
            return;
        }
        if (index < 0 || index >= queue.Count)
        {
            index = 0;
        }
        IndexedPlayQueueSong? songToPlay = null;
        try
        {
            await StopCoreAsync();
            if (requestVersion != Volatile.Read(ref _playRequestVersion)) return;
            State.PlayState = MediaPlaybackState.Buffering;
            if (queue != _queueManager.CurrentQueue || index >= queue.Count) return;
            songToPlay = queue[index];
            if (songToPlay?.Song is null)
            {
                _logger.ZLogInformation($"队列第 {index} 项是空的, 跳过播放");
                State.PlayState = MediaPlaybackState.Paused;
                return;
            }
            // 文件被移动或改名后, 队列/最近列表里仍是旧路径: 先按文件名, 再按 标题+歌手, 在库里找回同曲
            // 在线歌曲不适用：它的直链过期就该走重连，不能被替换成本地同名的另一首
            if (
                !songToPlay.Song.IsPlayAvailable
                && songToPlay.Song is not IBriefOnlineSongInfo
            )
            {
                var oldPath = songToPlay.Song.Path;
                var sameFile =
                    !string.IsNullOrEmpty(oldPath)
                        ? Data.MusicLibrary.Songs.FirstOrDefault(song =>
                            song.IsPlayAvailable
                            && string.Equals(
                                Path.GetFileName(song.Path),
                                Path.GetFileName(oldPath),
                                StringComparison.OrdinalIgnoreCase
                            )
                        )
                        : null;
                sameFile ??= Data.MusicLibrary.Songs.FirstOrDefault(song =>
                    song.IsPlayAvailable
                    && song.Title == songToPlay.Song.Title
                    && song.ArtistsStr == songToPlay.Song.ArtistsStr
                );
                if (sameFile is not null)
                {
                    _logger.ZLogInformation($"旧路径已失效, 在库中找到同曲: {oldPath} -> {sameFile.Path}");
                    songToPlay.Song = sameFile;
                }
            }
            State.CurrentBriefSong = songToPlay.Song;
            var detailedSong = await IDetailedSongInfoBase.CreateDetailedSongInfoAsync(songToPlay.Song);
            if (requestVersion != Volatile.Read(ref _playRequestVersion)) return;
            State.CurrentSong = detailedSong;
            State.PlayQueueIndex = index;
            _retriedOnlinePath = "";
            // 记一笔最近听过
            App.GetService<RecentPlayService>().Record(songToPlay.Song);
            _logger.ZLogInformation($"准备播放: {State.CurrentSong.Title} | 可播={State.CurrentSong.IsPlayAvailable} | 在线={State.CurrentSong.IsOnline}（流地址已隐藏）");
            if (!State.CurrentSong.IsPlayAvailable)
            {
                await HandleSongNotAvailableAsync(requestVersion, !shouldStop);
                return;
            }
            var couldPlay = await SetSource();
            if (requestVersion != Volatile.Read(ref _playRequestVersion)) return;
            if (!couldPlay && _audioEngine.LastLoadCanRetryOnlineSourceFailure)
            {
                await HandleSongNotAvailableAsync(requestVersion, !shouldStop);
                return;
            }
            _lyricManager.GetSongLyric();
            _smtcManager.SetButtonsEnabled(true, true, true, true);
            if (!shouldStop && couldPlay)
            {
                await Play();
            }
            else
            {
                State.PlayState = MediaPlaybackState.Paused;
            }
        }
        catch (Exception ex)
        {
            if (requestVersion != Volatile.Read(ref _playRequestVersion)) return;
            // 这里以前是空的 catch, 出什么事都看不见
            _logger.ZLogInformation(ex, $"播放失败: {songToPlay?.Song?.Title ?? "(未知歌曲)"}");
            State.PlayState = MediaPlaybackState.Paused;
        }
    }

    /// <summary>
    /// 设置播放源
    /// </summary>
    /// <returns></returns>
    private async Task<bool> SetSource()
    {
        var requestVersion = Volatile.Read(ref _playRequestVersion);
        BarViewAvailabilityChanged?.Invoke(true);
        await RepairCurrentPathAsync();
        if (requestVersion != Volatile.Read(ref _playRequestVersion)) return false;
        if (!await _audioEngine.LoadSongAsync())
        {
            return false;
        }
        if (requestVersion != Volatile.Read(ref _playRequestVersion)) return false;
        _smtcManager.UpdateMediaInfo();
        await _smtcManager.SetCoverImageAndUpdateAsync();
        return true;
    }

    /// <summary>
    /// 当前歌曲文件被移动或改名后, 按文件名 (再按 标题+歌手) 在库里换回可用的那一首
    /// </summary>
    private async Task RepairCurrentPathAsync()
    {
        var current = State.CurrentSong;
        var requestVersion = Volatile.Read(ref _playRequestVersion);
        var queue = _queueManager.CurrentQueue;
        var index = State.PlayQueueIndex;
        var path = current?.Path;
        // 在线歌曲不走这套：它的"路径"是有效期很短的直链，不存在只说明过期，不是被改名
        if (current is null || current.IsOnline || (File.Exists(path) && current.IsPlayAvailable))
        {
            return;
        }
        var match =
            !string.IsNullOrEmpty(path)
                ? Data.MusicLibrary.Songs.FirstOrDefault(song =>
                    song.IsPlayAvailable
                    && string.Equals(
                        Path.GetFileName(song.Path),
                        Path.GetFileName(path),
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                : null;
        match ??= Data.MusicLibrary.Songs.FirstOrDefault(song =>
            song.IsPlayAvailable
            && song.Title == current.Title
            && song.ArtistsStr == current.ArtistsStr
        );
        if (match is null)
        {
            return;
        }
        _logger.ZLogInformation($"当前歌曲路径失效, 已按库内同曲修复: {path} -> {match.Path}");
        var detailed = await IDetailedSongInfoBase.CreateDetailedSongInfoAsync(match);
        if (requestVersion != Volatile.Read(ref _playRequestVersion) || !ReferenceEquals(current, State.CurrentSong)) return;
        State.CurrentBriefSong = match;
        State.CurrentSong = detailed;
        if (queue == _queueManager.CurrentQueue && index >= 0 && index < queue.Count)
        {
            queue[index].Song = match;
        }
    }

    /// <summary>
    /// 播放上一曲
    /// </summary>
    public void PlayPreviousSong()
    {
        var prevIndex = _queueManager.GetPreviousSongIndex();
        PlaySongByIndex(prevIndex, false);
    }

    /// <summary>
    /// 播放下一曲
    /// </summary>
    public void PlayNextSong()
    {
        var (nextIndex, isLast) = _queueManager.GetNextSongIndex();
        PlaySongByIndex(nextIndex, isLast);
    }

    /// <summary>
    /// 用户手点"下一曲"：即便已经是队列末尾也接着唱，不要停在暂停态
    /// </summary>
    public void PlayNextSongKeeping()
    {
        var (nextIndex, _) = _queueManager.GetNextSongIndex();
        PlaySongByIndex(nextIndex, false);
    }

    /// <summary>
    /// 当前曲目出声后，提前把队列下一首的在线曲目缓存到本地；本地曲目留给无缝预载在临近曲尾时预热解码句柄。
    /// </summary>
    private void PrepareNextSongCache()
    {
        try
        {
            var queue = _queueManager.CurrentQueue;
            if (queue is null || queue.Count == 0) return;
            var (nextIndex, isLast) = _queueManager.GetNextSongIndex();
            if (isLast || nextIndex < 0 || nextIndex >= queue.Count) return;
            var next = queue[nextIndex].Song;
            if (next is not IBriefOnlineSongInfo online || !next.IsPlayAvailable) return;
            if (OnlinePlaybackCache.HasCachedFile(next, AudioQualityService.Level)) return;
            OnlinePlaybackCache.Prefetch(next, next.Path, AudioQualityService.Level);
        }
        catch (Exception ex)
        {
            _logger.ZLogDebug(ex, $"预取下一首缓存失败，曲尾按现有路径换歌");
        }
    }

    /// <summary>
    /// 清空播放队列(回调)
    /// </summary>
    public async void ClearPlayQueue()
    {
        await Stop();
        State.CurrentPlayingTime = TimeSpan.Zero;
        State.TotalPlayingTime = TimeSpan.Zero;
        _queueManager.Reset();
        _lyricManager.Reset();
        _smtcManager.SetButtonsEnabled(false, false, false, false);
        BarViewAvailabilityChanged?.Invoke(false);
    }

    /// <summary>
    /// 移除当前歌曲回调
    /// </summary>
    private void OnCurrentSongRemoved()
    {
        var shouldStop = !(State.PlayState == MediaPlaybackState.Playing);
        PlaySongByIndex(State.PlayQueueIndex, shouldStop);
    }

    /// <summary>
    /// 切换播放/暂停状态
    /// </summary>
    public async void PlayPauseUpdate()
    {
        try
        {
            // 还没有当前歌曲: 队列里有歌就从待播位置开始播, 队列空就给一句提示,
            // 之前这里静默返回, 用户点播放/点黑胶像按在死键上
            if (State.CurrentSong is null)
            {
                var queue = _queueManager.CurrentQueue;
                if (queue is { Count: > 0 })
                {
                    var index = State.PlayQueueIndex;
                    if (index < 0 || index >= queue.Count)
                    {
                        index = 0;
                    }
                    PlaySongByIndex(index, false);
                }
                else
                {
                    StrongReferenceMessenger.Default.Send(
                        new LogMessage(LogLevel.Warning, "先从搜索结果或音乐库里选一首歌")
                    );
                }
                return;
            }
            if (State.PlayState == MediaPlaybackState.Paused)
            {
                await Play();
            }
            else
            {
                await Pause();
            }
        }
        catch
        {
            // async void 里抛出去就是整个进程退出, 这里必须吃掉
        }
    }

    /// <summary>
    /// 切换静音状态
    /// </summary>
    public void MuteUnmuteUpdate() => State.IsMute = !State.IsMute;

    /// <summary>
    /// 播放
    /// </summary>
    public async Task Play()
    {
        var requestVersion = Volatile.Read(ref _playRequestVersion);
        await RepairCurrentPathAsync();
        if (requestVersion != Volatile.Read(ref _playRequestVersion)) return;
        var success = await _audioEngine.PlayAsync();
        if (requestVersion != Volatile.Read(ref _playRequestVersion)) return;
        if (success)
        {
            RequestExtendedExecution();
            _positionUpdateTimer?.Dispose();
            _positionUpdateTimer = new Timer(
                UpdateTimerHandler,
                null,
                TimeSpan.FromMilliseconds(0),
                TimeSpan.FromMilliseconds(250)
            );
            State.PlayState = MediaPlaybackState.Playing;
            _smtcManager.UpdatePlaybackStatus(MediaPlaybackStatus.Playing);
            PrepareNextSongCache();
        }
        else
        {
            State.PlayState = MediaPlaybackState.Paused;
            // 播放失败必须让人看得见, 不然就是"点了没反应"
            if (State.CurrentSong is { } failedSong)
            {
                _logger.SongPlaybackError(failedSong.Title);
            }
        }
    }

    /// <summary>
    /// 暂停
    /// </summary>
    public async Task Pause()
    {
        var requestVersion = Interlocked.Increment(ref _playRequestVersion);
        RefreshGaplessPlayRequestVersion(requestVersion);
        await _audioEngine.PauseAsync();
        ClearExtendedExecution();
        State.PlayState = MediaPlaybackState.Paused;

        _smtcManager.UpdatePlaybackStatus(MediaPlaybackStatus.Paused);
        _positionUpdateTimer?.Dispose();
        _positionUpdateTimer = null;
    }

    /// <summary>
    /// 停止
    /// </summary>
    public Task Stop()
    {
        Interlocked.Increment(ref _playRequestVersion);
        return StopCoreAsync();
    }

    private async Task StopCoreAsync()
    {
        InvalidateGapless();
        await _audioEngine.StopAsync();
        ClearExtendedExecution();
        State.PlayState = MediaPlaybackState.Paused;

        _smtcManager.UpdatePlaybackStatus(MediaPlaybackStatus.Paused);
        _lyricManager.Reset();
        _positionUpdateTimer?.Dispose();
        _positionUpdateTimer = null;
    }

    /// <summary>
    /// 计时器更新回调
    /// </summary>
    private async void UpdateTimerHandler(object? _)
    {
        if (Interlocked.Exchange(ref _positionUpdateRunning, 1) != 0) return;
        try
        {
        if (!_updatable || State.PlayState != MediaPlaybackState.Playing)
        {
            return;
        }
        await ConsumeGaplessTransitionAsync();
        await _audioEngine.UpdatePositionAsync();
        _lyricManager.UpdateCurrentLyric();
        _smtcManager.UpdateTimelinePosition();
        await ScheduleGaplessPreparationAsync();
        }
        catch (Exception ex)
        {
            _logger.ZLogWarning(ex, $"更新播放进度时发生错误");
        }
        finally { Volatile.Write(ref _positionUpdateRunning, 0); }
    }

    /// <summary>
    /// 设置独占模式
    /// </summary>
    /// <param name="isExclusive"></param>
    public async void SetExclusiveMode(bool isExclusive)
    {
        if (State.IsExclusiveMode == isExclusive)
        {
            return;
        }
        _updatable = false;
        InvalidateGapless();
        await _audioEngine.SetExclusiveModeAsync(
            isExclusive,
            State.PlayState == MediaPlaybackState.Playing
        );
        _updatable = true;
    }

    /// <summary>
    /// 快退10秒
    /// </summary>
    public async void SkipBack10s()
    {
        InvalidateGapless();
        _updatable = false;
        await _audioEngine.SkipBack10sAsync();
        _lyricManager.UpdateCurrentLyric();
        _updatable = true;
    }

    /// <summary>
    /// 按秒数相对跳转（正数前进，负数后退）
    /// </summary>
    public async void SeekBySeconds(double seconds)
    {
        InvalidateGapless();
        _updatable = false;
        await _audioEngine.SeekBySecondsAsync(seconds);
        _lyricManager.UpdateCurrentLyric();
        _updatable = true;
    }

    /// <summary>
    /// 快进30秒
    /// </summary>
    public async void SkipForward30s()
    {
        InvalidateGapless();
        _updatable = false;
        await _audioEngine.SkipForward30sAsync();
        _lyricManager.UpdateCurrentLyric();
        _updatable = true;
    }

    /// <summary>
    /// 鼠标或键盘拖动进度条时调用, 仅更新歌词
    /// </summary>
    /// <param name="time"></param>
    public void LyricUpdateByPercentage(double sliderValue, bool stopUpdate)
    {
        if (stopUpdate)
        {
            _updatable = false;
        }
        State.CurrentPlayingTime = TimeSpan.FromMilliseconds(
            sliderValue * State.TotalPlayingTime.TotalMilliseconds / 100
        );
        _lyricManager.UpdateCurrentLyric();
    }

    /// <summary>
    /// 鼠标或键盘拖动进度条完成后调用, 设置播放位置
    /// </summary>
    /// <param name="time"></param>
    public async void SetPositionByPercentage(double sliderValue)
    {
        InvalidateGapless();
        _updatable = false;
        try
        {
            State.CurrentPlayingTime = TimeSpan.FromMilliseconds(
                sliderValue * State.TotalPlayingTime.TotalMilliseconds / 100
            );
            await _audioEngine.SetPositionAsync(State.CurrentPlayingTime.TotalSeconds);
            _lyricManager.UpdateCurrentLyric();
        }
        finally
        {
            _updatable = true;
        }
    }

    /// <summary>
    /// 点击歌词时调用, 设置播放位置
    /// </summary>
    /// <param name="time"></param>
    public async void LyricPositionUpdate(double time)
    {
        InvalidateGapless();
        _updatable = false;
        State.CurrentPlayingTime = TimeSpan.FromMilliseconds(time);
        await _audioEngine.SetPositionAsync(time / 1000);
        _lyricManager.UpdateCurrentLyric();
        _updatable = true;
    }

    public async void LoadStateAsync()
    {
        await State.LoadStateAsync();
        if (Data.IsFileActivationLaunch)
        {
            BarViewAvailabilityChanged?.Invoke(true);
            _loadTcs.TrySetResult();
            return;
        }
        await _queueManager.LoadStateAsync();
        if (State.CurrentSong is not null)
        {
            await SetSource();
            _lyricManager.GetSongLyric();
            _smtcManager.SetButtonsEnabled(true, true, true, true);
        }
        BarViewAvailabilityChanged?.Invoke(
            State.CurrentSong is not null && State.PlayQueueCount > 0
        );
        _loadTcs.TrySetResult();
    }

    public async Task SaveStateAsync()
    {
        await State.SaveStateAsync();
        await _queueManager.SaveStateAsync();
        // 退出/挂起前把音效键一并落盘；setter 写入是 fire-and-forget，
        // 仅靠对话框关闭冲刷会在异常退出时丢失最后一次 EQ/声场调整。
        await Settings.PersistSoundSettingsAsync();
    }

    private readonly object _disposeGate = new();
    private Task? _disposeTask;

    public void Dispose() => _ = DisposeAsync();

    public Task DisposeAsync()
    {
        lock (_disposeGate) return _disposeTask ??= DisposeCoreAsync();
    }

    private async Task DisposeCoreAsync()
    {
        _audioEngine.PlaybackEnded -= OnPlaybackEnded;
        _audioEngine.PlaybackFailed -= OnPlaybackFailed;
        try
        {
            DisposeGapless();
            await Stop();
        }
        catch (Exception ex)
        {
            CrashDiagnostics.RecordException("player-stop-failed", ex);
        }
        await _audioEngine.DisposeAsync();
        try
        {
            _queueManager.OnPlayQueueEmpty -= ClearPlayQueue;
            _queueManager.OnCurrentSongRemoved -= OnCurrentSongRemoved;
            _smtcManager.ButtonPressed -= OnSMTCButtonPressed;
            _smtcManager.PlaybackPositionChangeRequested -= OnSMTCPlaybackPositionChangeRequested;
            _smtcManager.Dispose();
            ClearExtendedExecution();
            GC.SuppressFinalize(this);
        }
        catch (Exception ex)
        {
            CrashDiagnostics.RecordException("player-cleanup-failed", ex);
        }
    }

    private async void RequestExtendedExecution()
    {
        if (_extendedExecutionSession is not null)
        {
            return;
        }

        var newSession = new ExtendedExecutionSession
        {
            Reason = ExtendedExecutionReason.Unspecified,
            Description = "Playing Music",
        };

        newSession.Revoked += ExtendedExecutionSession_Revoked;

        var result = await newSession.RequestExtensionAsync();
        if (result == ExtendedExecutionResult.Allowed)
        {
            _extendedExecutionSession = newSession;
        }
        else
        {
            newSession.Dispose();
        }

        // 同时阻止系统进入睡眠（非显示器关闭后的睡眠）
        _ = ExternFunction.SetThreadExecutionState(
            (uint)(
                ExternFunction.EXECUTION_STATE.ES_SYSTEM_REQUIRED
                | ExternFunction.EXECUTION_STATE.ES_CONTINUOUS
            )
        );
    }

    private void ExtendedExecutionSession_Revoked(
        object sender,
        ExtendedExecutionRevokedEventArgs args
    )
    {
        ClearExtendedExecution();
    }

    private void ClearExtendedExecution()
    {
        if (_extendedExecutionSession is not null)
        {
            _extendedExecutionSession.Revoked -= ExtendedExecutionSession_Revoked;
            _extendedExecutionSession.Dispose();
            _extendedExecutionSession = null;
        }

        // 允许系统正常进入睡眠
        _ = ExternFunction.SetThreadExecutionState(
            (uint)ExternFunction.EXECUTION_STATE.ES_CONTINUOUS
        );
    }
}
