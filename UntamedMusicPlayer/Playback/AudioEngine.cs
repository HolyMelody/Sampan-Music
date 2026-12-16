using System.Collections.Concurrent;
using System.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using UntamedMusicPlayer.Models;
using UntamedMusicPlayer.Services;
using Windows.Media.Playback;
using ZLogger;

namespace UntamedMusicPlayer.Playback;

public sealed partial class AudioEngine : IDisposable
{
    private readonly ILogger _logger = LoggingService.CreateLogger<AudioEngine>();
    private readonly DispatcherQueue? _dispatcher = DispatcherQueue.GetForCurrentThread();

    /// <summary>
    /// 当前线程拿不到调度队列时退回主窗口的, 避免空引用把回调打断
    /// </summary>
    private void Post(Action action)
    {
        var dispatcher = _dispatcher ?? Data.MainWindow?.DispatcherQueue;
        if (dispatcher is null || dispatcher.HasThreadAccess)
        {
            action();
            return;
        }
        dispatcher.TryEnqueue(() => action());
    }
    private readonly SharedPlaybackState _state;
    private NativePlaybackCallback? _playbackEndedNativeCallback;
    private NativePlaybackCallback? _playbackFailedNativeCallback;

    // 专用播放线程相关
    private readonly Thread _playbackThread;
    private readonly BlockingCollection<Action> _taskQueue;
    private readonly object _queueGate = new();
    private Task? _disposeTask;
    private volatile bool _isDisposed = false;
    private bool _hasLoadedSong = false;
    private int _lastLoadCanRetrySourceFailure;
    private double _lastAppliedSpeed = 1.0;
    private double _lastAppliedPitch;
    private long _streamVersion;
    private volatile bool _seekPending;
    private double _seekTargetSeconds;
    private long _seekRetryVersion;
    private int _seekRetryAttempts;

    public event Action? PlaybackEnded;
    public event Action? PlaybackFailed;

    public AudioEngine(SharedPlaybackState state)
    {
        _state = state;

        // 初始化任务队列和取消令牌
        _taskQueue = new(new ConcurrentQueue<Action>());

        // 创建并启动专用播放线程
        _playbackThread = new Thread(PlaybackThreadProc)
        {
            Name = "Bass Playback Thread",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
        };
        _playbackThread.Start();

        InitializeAsync();
    }

    private async void InitializeAsync()
    {
        try
        {
            await ExecuteOnPlaybackThreadAsync(InitializeBass);
            await ExecuteOnPlaybackThreadAsync(() => NativeMethods.SetPitch(_state.PitchSemitones));
            _lastAppliedPitch = _state.PitchSemitones;
            _lastAppliedSpeed = _state.Speed;
            lock (_queueGate)
            {
                if (_isDisposed) return;
                _state.PropertyChanged += OnStateChanged;
                InitializeLoudness();
            }
            // 引擎就绪后按已回读的设置回推一次均衡/声场，避免启动回读早于 BASS 初始化而被丢弃。
            await ExecuteOnPlaybackThreadAsync(() =>
            {
                PushEqualizer();
                PushSoundField();
            });
        }
        catch (Exception ex)
        {
            _logger.ZLogError(ex, $"音频引擎初始化失败");
        }
    }

    /// <summary>
    /// 播放线程处理过程
    /// </summary>
    private void PlaybackThreadProc()
    {
        try
        {
            // CompleteAdding drains all accepted work before the final native cleanup.
            foreach (var task in _taskQueue.GetConsumingEnumerable())
            {
                try
                {
                    task.Invoke();
                }
                catch (Exception ex)
                {
                    _logger.ZLogError(ex, $"播放线程任务执行失败");
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// 在播放线程上异步执行操作
    /// </summary>
    private Task ExecuteOnPlaybackThreadAsync(Action action)
    {
        return ExecuteOnPlaybackThreadAsync(() => { action(); return true; });
    }

    /// <summary>
    /// 在播放线程上异步执行操作并等待结果
    /// </summary>
    private Task<T> ExecuteOnPlaybackThreadAsync<T>(Func<T> func)
    {
        if (Thread.CurrentThread == _playbackThread)
        {
            if (_isDisposed) return Task.FromResult(default(T)!);
            try { return Task.FromResult(func()); }
            catch (Exception ex) { return Task.FromException<T>(ex); }
        }
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Admission and CompleteAdding share this lock: accepted work always has
        // a consumer, and submissions after shutdown never call a disposed queue.
        lock (_queueGate)
        {
            if (_isDisposed) return Task.FromResult(default(T)!);
            _taskQueue.Add(() =>
            {
                try { tcs.SetResult(func()); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
        }
        return tcs.Task;
    }

    private async void OnStateChanged(object? _, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SharedPlaybackState.Volume):
                if (!_state.IsMute)
                {
                    await ExecuteOnPlaybackThreadAsync(() => SetVolume(_state.Volume / 100.0));
                }
                break;
            case nameof(SharedPlaybackState.IsMute):
                await ExecuteOnPlaybackThreadAsync(() =>
                    SetVolume(_state.IsMute ? 0.0 : _state.Volume / 100.0)
                );
                break;
            case nameof(SharedPlaybackState.Speed):
                await ExecuteOnPlaybackThreadAsync(() => SetSpeed(_state.Speed));
                break;
            case nameof(SharedPlaybackState.PitchSemitones):
                await ExecuteOnPlaybackThreadAsync(() => SetPitch(_state.PitchSemitones));
                break;
        }
    }

    /// <summary>
    /// 初始化Bass音频库
    /// </summary>
    private bool InitializeBass()
    {
        _playbackEndedNativeCallback = OnPlaybackEnded;
        _playbackFailedNativeCallback = OnPlaybackFailed;
        NativeMethods.SetCallbacks(_playbackEndedNativeCallback, _playbackFailedNativeCallback);

        if (!NativeMethods.Initialize())
        {
            if (NativeMethods.IsLastErrorBusy())
            {
                _logger.PlaybackDeviceBusy();
                return false;
            }
            _logger.ZLogInformation($"Bass初始化失败, 错误码: {NativeMethods.GetLastError()}");
            return false;
        }

        return true;
    }

    /// <summary>
    /// 播放结束回调
    /// </summary>
    private void OnPlaybackEnded()
    {
        var version = Volatile.Read(ref _streamVersion);
        Post(() => { if (version == Volatile.Read(ref _streamVersion)) PlaybackEnded?.Invoke(); });
    }

    /// <summary>
    /// 播放失败回调
    /// </summary>
    private void OnPlaybackFailed()
    {
        var version = Volatile.Read(ref _streamVersion);
        Post(() => { if (version == Volatile.Read(ref _streamVersion)) PlaybackFailed?.Invoke(); });
    }

    /// <summary>
    /// 载入要播放的歌曲
    /// </summary>
    public async Task<bool> LoadSongAsync()
    {
        var song = _state.CurrentSong;
        var version = Interlocked.Increment(ref _streamVersion);
        if (song is null) return false;

        // 在线曲目先完整缓冲到本地缓存文件再出声；本地文件路径不受影响。
        var resolved = await ResolvePlaybackSourceAsync(song).ConfigureAwait(false);
        if (version != Volatile.Read(ref _streamVersion) || !ReferenceEquals(song, _state.CurrentSong)) return false;

        return await ExecuteOnPlaybackThreadAsync(() =>
        {
            Volatile.Write(ref _lastLoadCanRetrySourceFailure, 0);
            if (version != Volatile.Read(ref _streamVersion) || !ReferenceEquals(song, _state.CurrentSong)) return false;
            _hasLoadedSong = false;
            InvalidateSeek();
            if (_state.CurrentSong is null)
            {
                return false;
            }

            ApplyLoudnessForCurrentSong();
            song = _state.CurrentSong;
            var (streamPath, isOnlineStream, cacheHit) = resolved;
            if (cacheHit) _logger.ZLogInformation($"使用在线歌曲本地缓存: {song.Title}");

            var success = NativeMethods.LoadSong(
                streamPath,
                isOnlineStream,
                _state.IsExclusiveMode,
                _state.IsMute ? 0.0 : _state.Volume / 100.0,
                _state.Speed,
                out var totalSeconds
            );

            if (!success)
            {
                var error = NativeMethods.GetLastError();
                InvalidateUnreadableCache(song, cacheHit, error);
                if (error == 46)
                {
                    _logger.PlaybackDeviceBusy();
                    return false;
                }
                Volatile.Write(ref _lastLoadCanRetrySourceFailure,
                    song.IsOnline && (IsRetryableOnlineSourceError(error) || cacheHit && error == 6) ? 1 : 0);
                _logger.ZLogInformation(
                    $"创建Bass流失败, 错误码: {error}, 歌曲: {song.Title}, 在线={song.IsOnline}（流地址已隐藏）"
                );
                return false;
            }

            if (version != Volatile.Read(ref _streamVersion))
            {
                NativeMethods.Stop();
                return false;
            }
            _hasLoadedSong = true;
            if (song.IsOnline && !cacheHit)
            {
                OnlinePlaybackCache.Prefetch(song, song.Path, AudioQualityService.Level);
            }
            _lastAppliedSpeed = _state.Speed;
            Post(() => { if (version == Volatile.Read(ref _streamVersion)) _state.TotalPlayingTime = TimeSpan.FromSeconds(totalSeconds); });
            _lastAppliedPitch = _state.PitchSemitones;
            // 新流是一张干净的 DSP 图，均衡与混响不会从旧流继承过来，这里按当前设置重挂。
            PushEqualizer();
            PushSoundField();
            return true;
        });
    }

    /// <summary>
    /// 释放音频流
    /// </summary>
    private void FreeStreams()
    {
        OnlinePlaybackCache.CancelPending();
        NativeMethods.CancelPreload();
        NativeMethods.Stop();
        _hasLoadedSong = false;
        InvalidateSeek();
    }

    private void InvalidateSeek()
    {
        _seekPending = false;
        Interlocked.Increment(ref _seekRetryVersion);
    }

    /// <summary>
    /// 播放
    /// </summary>
    public Task<bool> PlayAsync()
    {
        var song = _state.CurrentSong;
        var version = Volatile.Read(ref _streamVersion);
        return ExecuteOnPlaybackThreadAsync(() =>
        {
            if (version != Volatile.Read(ref _streamVersion) || !ReferenceEquals(song, _state.CurrentSong)) return false;
            if (!_hasLoadedSong && !LoadCurrentSongOnPlaybackThread())
            {
                return false;
            }

            // 没有歌曲时直接返回, 否则下面报错分支会解引用 null 把进程带走
            if (song is null)
            {
                return false;
            }

            if (NativeMethods.Play(_state.IsExclusiveMode))
            {
                LogOutputInfo();
                return true;
            }

            if (NativeMethods.IsLastErrorBusy())
            {
                _logger.PlaybackDeviceBusy();
                return false;
            }

            if (_state.IsExclusiveMode)
            {
                _logger.SongPlaybackError(song.Title);
                _logger.ZLogInformation(
                    $"独占播放失败, 错误码: {NativeMethods.GetLastError()}, 歌曲: {song.Title}"
                );
                return false;
            }

            _logger.ZLogInformation(
                $"共享播放失败, 错误码: {NativeMethods.GetLastError()}, 歌曲: {song.Title}"
            );
            return false;
        });
    }

    internal bool LastLoadCanRetryOnlineSourceFailure =>
        Volatile.Read(ref _lastLoadCanRetrySourceFailure) != 0;

    /// <summary>
    /// 暂停
    /// </summary>
    public Task PauseAsync() =>
        ExecuteOnPlaybackThreadAsync(() => NativeMethods.Pause(_state.IsExclusiveMode));

    /// <summary>
    /// 停止
    /// </summary>
    public Task StopAsync()
    {
        Interlocked.Increment(ref _streamVersion);
        return ExecuteOnPlaybackThreadAsync(FreeStreams);
    }

    /// <summary>
    /// 设置播放速度
    /// </summary>
    private void SetSpeed(double speed)
    {
        if (_hasLoadedSong)
        {
            NativeMethods.CancelPreload();
            var previousSpeed = _lastAppliedSpeed;
            var hadTempoStream = Math.Abs(previousSpeed - 1.0) > 0.001 || Math.Abs(_lastAppliedPitch) > 0.001;
            var needsTempoStream = Math.Abs(speed - 1.0) > 0.001 || Math.Abs(_lastAppliedPitch) > 0.001;
            if (hadTempoStream != needsTempoStream)
            {
                var position = Math.Max(0, NativeMethods.GetPositionSeconds());
                var wasPlaying = _state.PlayState == MediaPlaybackState.Playing;
                NativeMethods.Stop();
                _hasLoadedSong = false;
                if (!LoadCurrentSongOnPlaybackThread())
                {
                    Post(() => _state.PlayState = MediaPlaybackState.Paused);
                    return;
                }
                if (!NativeMethods.SetPositionSeconds(position))
                {
                    _logger.ZLogWarning($"倍速切换后恢复位置失败, 错误码: {NativeMethods.GetLastError()}");
                    Post(() => _state.PlayState = MediaPlaybackState.Paused);
                    return;
                }
                if (wasPlaying && !NativeMethods.Play(_state.IsExclusiveMode))
                {
                    _logger.ZLogWarning($"倍速切换后恢复播放失败, 错误码: {NativeMethods.GetLastError()}");
                    Post(() => _state.PlayState = MediaPlaybackState.Paused);
                }
                if (wasPlaying) LogOutputInfo();
                _lastAppliedSpeed = speed;
                return;
            }
            NativeMethods.SetSpeed(speed);
            _lastAppliedSpeed = speed;
        }
    }

    private void SetPitch(double semitones)
    {
        // A prepared next song carries the previous pitch even when topology stays the same.
        NativeMethods.CancelPreload();
        if (!_hasLoadedSong)
        {
            NativeMethods.SetPitch(semitones);
            _lastAppliedPitch = semitones;
            return;
        }

        var hadTempoStream = Math.Abs(_lastAppliedSpeed - 1.0) > 0.001 || Math.Abs(_lastAppliedPitch) > 0.001;
        var needsTempoStream = Math.Abs(_lastAppliedSpeed - 1.0) > 0.001 || Math.Abs(semitones) > 0.001;
        NativeMethods.SetPitch(semitones);
        if (hadTempoStream != needsTempoStream)
        {
            var position = Math.Max(0, NativeMethods.GetPositionSeconds());
            var wasPlaying = _state.PlayState == MediaPlaybackState.Playing;
            NativeMethods.Stop();
            _hasLoadedSong = false;
            if (!LoadCurrentSongOnPlaybackThread())
            {
                Post(() => _state.PlayState = MediaPlaybackState.Paused);
                _lastAppliedPitch = semitones;
                return;
            }
            if (!NativeMethods.SetPositionSeconds(position))
            {
                _logger.ZLogWarning($"音高切换后恢复位置失败, 错误码: {NativeMethods.GetLastError()}");
                Post(() => _state.PlayState = MediaPlaybackState.Paused);
                _lastAppliedPitch = semitones;
                return;
            }
            if (wasPlaying && !NativeMethods.Play(_state.IsExclusiveMode))
            {
                _logger.ZLogWarning($"音高切换后恢复播放失败, 错误码: {NativeMethods.GetLastError()}");
                Post(() => _state.PlayState = MediaPlaybackState.Paused);
            }
            if (wasPlaying) LogOutputInfo();
        }
        _lastAppliedPitch = semitones;
    }

    private bool LoadCurrentSongOnPlaybackThread()
    {
        Volatile.Write(ref _lastLoadCanRetrySourceFailure, 0);
        Interlocked.Increment(ref _streamVersion);
        InvalidateSeek();
        var song = _state.CurrentSong;
        if (song is null)
        {
            return false;
        }

        ApplyLoudnessForCurrentSong();
        var (streamPath, isOnlineStream, cacheHit) = ResolvePlaybackSource(song);
        if (cacheHit) _logger.ZLogInformation($"使用在线歌曲本地缓存: {song.Title}");
        var success = NativeMethods.LoadSong(
            streamPath,
            isOnlineStream,
            _state.IsExclusiveMode,
            _state.IsMute ? 0.0 : _state.Volume / 100.0,
            _state.Speed,
            out var totalSeconds
        );
        if (!success)
        {
            var error = NativeMethods.GetLastError();
            InvalidateUnreadableCache(song, cacheHit, error);
            if (error != 46)
                Volatile.Write(ref _lastLoadCanRetrySourceFailure,
                    song.IsOnline && (IsRetryableOnlineSourceError(error) || cacheHit && error == 6) ? 1 : 0);
            _logger.ZLogInformation($"倍速切换后重建Bass流失败, 错误码: {error}, 歌曲: {song.Title}");
            return false;
        }

        _hasLoadedSong = true;
        if (song.IsOnline && !cacheHit)
        {
            OnlinePlaybackCache.Prefetch(song, song.Path, AudioQualityService.Level);
        }
        Post(() => _state.TotalPlayingTime = TimeSpan.FromSeconds(totalSeconds));
        // 倍速/音高重建流同样会丢掉挂在旧流上的效果，重建成功即重挂。
        PushEqualizer();
        PushSoundField();
        return true;
    }

    internal static bool IsRetryableOnlineSourceError(int error) =>
        error is 2 or 40 or 41 or 44;

    private async Task<(string Path, bool IsOnline, bool CacheHit)> ResolvePlaybackSourceAsync(UntamedMusicPlayer.Contracts.Models.IDetailedSongInfoBase song)
    {
        if (!song.IsOnline) return (song.Path, false, false);
        if (OnlinePlaybackCache.TryGetCachedPath(song, AudioQualityService.Level, out var cachedPath))
            return (cachedPath, false, true);
        // 未命中缓存：完整下载到本地缓存文件；失败再回退直链流式播放，保留原有在线重试链路。
        var cached = await OnlinePlaybackCache.EnsureCachedAsync(song, song.Path, AudioQualityService.Level).ConfigureAwait(false);
        return cached is not null
            ? (cached, false, true)
            : (song.Path, true, false);
    }

    private (string Path, bool IsOnline, bool CacheHit) ResolvePlaybackSource(UntamedMusicPlayer.Contracts.Models.IDetailedSongInfoBase song)
    {
        if (song.IsOnline && OnlinePlaybackCache.TryGetCachedPath(song, AudioQualityService.Level, out var cachedPath))
            return (cachedPath, false, true);
        return (song.Path, song.IsOnline, false);
    }

    private static void InvalidateUnreadableCache(UntamedMusicPlayer.Contracts.Models.IDetailedSongInfoBase song, bool cacheHit, int error)
    {
        // Device contention and output-format failures must not erase valid media.
        // BASS file-open/file-format/codec errors allow the normal online retry to
        // resolve a fresh URL and refill a damaged or no-longer-readable entry.
        if (cacheHit && error is 2 or 6 or 41 or 44)
            OnlinePlaybackCache.Invalidate(song, AudioQualityService.Level);
    }

    /// <summary>
    /// 设置音量
    /// </summary>
    private void SetVolume(double volume)
    {
        if (_hasLoadedSong)
        {
            NativeMethods.SetVolume(volume);
        }
    }

    /// <summary>
    /// 设置独占模式
    /// </summary>
    public Task SetExclusiveModeAsync(bool isExclusive, bool isPlaying)
    {
        return ExecuteOnPlaybackThreadAsync(() =>
        {
            _state.IsExclusiveMode = isExclusive;
            if (!_hasLoadedSong)
            {
                return;
            }
            var position = GetPositionSeconds();
            FreeStreams();
            if (!LoadCurrentSongOnPlaybackThread())
            {
                Post(() => _state.PlayState = MediaPlaybackState.Paused);
                return;
            }
            SetPositionInternal(position);
            if (isPlaying)
            {
                if (!NativeMethods.Play(isExclusive))
                {
                    Post(() => _state.PlayState = MediaPlaybackState.Paused);
                }
                else LogOutputInfo();
            }
        });
    }

    /// <summary>
    /// 随着计时器更新播放进度
    /// </summary>
    public async Task UpdatePositionAsync()
    {
        var version = Volatile.Read(ref _streamVersion);
        // 拖动跳转尚未在原生侧落定时，定时器不回写旧位置，避免进度条弹回原点。
        if (_seekPending)
        {
            var pendingPosition = await ExecuteOnPlaybackThreadAsync(GetPositionSeconds);
            if (pendingPosition >= 0 && Math.Abs(pendingPosition - _seekTargetSeconds) <= 1.5)
            {
                _seekPending = false;
                Post(() => { if (version == Volatile.Read(ref _streamVersion)) _state.CurrentPlayingTime = TimeSpan.FromSeconds(_seekTargetSeconds); });
            }
            return;
        }
        var position = await ExecuteOnPlaybackThreadAsync(GetPositionSeconds);
        if (position >= 0)
        {
            var tcs = new TaskCompletionSource<bool>();
            Post(() =>
            {
                if (version == Volatile.Read(ref _streamVersion)) _state.CurrentPlayingTime = TimeSpan.FromSeconds(position);
                tcs.SetResult(true);
            });
            await tcs.Task;
        }
    }

    /// <summary>
    /// 快退10秒
    /// </summary>
    public Task SkipBack10sAsync() =>
        ExecuteOnPlaybackThreadAsync(() =>
        {
            var currentPosition = GetPositionSeconds();
            if (currentPosition >= 0)
            {
                var newPosition = Math.Max(0, currentPosition - 10);
                SetPositionInternal(newPosition);
            }
        });

    /// <summary>
    /// 按秒数相对跳转（正数前进，负数后退）
    /// </summary>
    public Task SeekBySecondsAsync(double seconds) =>
        ExecuteOnPlaybackThreadAsync(() =>
        {
            var currentPosition = GetPositionSeconds();
            if (currentPosition >= 0)
            {
                var newPosition = Math.Clamp(
                    currentPosition + seconds,
                    0,
                    _state.TotalPlayingTime.TotalSeconds
                );
                SetPositionInternal(newPosition);
            }
        });

    /// <summary>
    /// 快进30秒
    /// </summary>
    public Task SkipForward30sAsync() =>
        ExecuteOnPlaybackThreadAsync(() =>
        {
            var currentPosition = GetPositionSeconds();
            if (currentPosition >= 0)
            {
                var newPosition = Math.Min(
                    _state.TotalPlayingTime.TotalSeconds,
                    currentPosition + 30
                );
                SetPositionInternal(newPosition);
            }
        });

    /// <summary>
    /// 获取当前播放位置（秒）
    /// </summary>
    private double GetPositionSeconds() => _hasLoadedSong ? NativeMethods.GetPositionSeconds() : -1;

    /// <summary>
    /// 设置播放位置（秒）
    /// </summary>
    public Task SetPositionAsync(double targetSeconds) =>
        ExecuteOnPlaybackThreadAsync(() => SetPositionInternal(targetSeconds));

    /// <summary>
    /// 设置播放位置（秒）- 内部方法
    /// </summary>
    private void SetPositionInternal(double targetSeconds)
    {
        if (!_hasLoadedSong) return;
        _seekPending = true;
        _seekTargetSeconds = targetSeconds;
        _seekRetryAttempts = 0;
        var ok = NativeMethods.SetPositionSeconds(targetSeconds);
        // 无论成败都保留拖动后的位置：失败时不弹回原点，稍后在播放线程上重试。
        Post(() =>
        {
            if (_hasLoadedSong) _state.CurrentPlayingTime = TimeSpan.FromSeconds(targetSeconds);
        });
        if (ok)
        {
            _seekPending = false;
        }
        else
        {
            ScheduleSeekRetry();
        }
    }

    /// <summary>
    /// 目标位置尚未缓冲好时，延迟重试跳转；重试次数封顶，超出后保留进度条位置等待下一次 seek。
    /// </summary>
    private void ScheduleSeekRetry()
    {
        var version = Interlocked.Increment(ref _seekRetryVersion);
        _ = Task.Run(async () =>
        {
            await Task.Delay(800).ConfigureAwait(false);
            if (version != Volatile.Read(ref _seekRetryVersion)) return;
            await ExecuteOnPlaybackThreadAsync(() =>
            {
                if (!_hasLoadedSong || !_seekPending) return;
                if (NativeMethods.SetPositionSeconds(_seekTargetSeconds))
                {
                    _seekPending = false;
                    var target = _seekTargetSeconds;
                    Post(() => { if (_hasLoadedSong) _state.CurrentPlayingTime = TimeSpan.FromSeconds(target); });
                    return;
                }
                if (++_seekRetryAttempts < 4)
                {
                    ScheduleSeekRetry();
                }
                // 缓冲迟迟跟不上：停止重试，进度条保留在拖动目标，等待下一次 seek 或切歌，不弹回原点。
            });
        });
    }

    /// <summary>
    /// 均衡器更新排入播放线程，避免在线开流持锁时阻塞 UI。
    /// </summary>
    public void RefreshEqualizer() => _ = ExecuteOnPlaybackThreadAsync(PushEqualizer);

    public void RefreshSoundField() => _ = ExecuteOnPlaybackThreadAsync(PushSoundField);

    /// <summary>
    /// 只在播放线程内调用：均衡挂在 BASS 的 stream 上，换歌重建流后就没了，
    /// 所以载入成功后要按当前设置重新挂一遍，不能只在对话框里推。
    /// </summary>
    private void PushEqualizer()
    {
        try
        {
            var bands = Settings.EqualizerBands;
            if (bands.Length < 10)
            {
                return;
            }
            NativeMethods.SetEqualizerEx(
                Settings.IsEqualizerOn ? 1 : 0,
                bands[0],
                bands[1],
                bands[2],
                bands[3],
                bands[4],
                bands[5],
                bands[6],
                bands[7],
                bands[8],
                bands[9],
                Settings.EqualizerPreampDb,
                Settings.EqualizerAutoHeadroom ? 1 : 0
            );
        }
        catch (Exception ex)
        {
            _logger.ZLogInformation(ex, $"应用均衡器设置失败");
        }
    }

    /// <summary>只在播放线程内调用：空间混响同样跟着 stream 走，换歌要重挂。</summary>
    private void PushSoundField()
    {
        try { NativeMethods.SetSoundField(Settings.ReverbMixPercent / 100.0); }
        catch (Exception ex) { _logger.ZLogInformation(ex, $"应用空间混响设置失败"); }
    }

    public void Dispose() => _ = DisposeAsync();

    public Task DisposeAsync()
    {
        lock (_queueGate)
        {
            if (_disposeTask is not null) return _disposeTask;
            _isDisposed = true;
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _disposeTask = FinishQueueDisposalAsync(completion.Task);
            _state.PropertyChanged -= OnStateChanged;
            try { ShutdownLoudness(); }
            catch (Exception ex) { _logger.ZLogError(ex, $"响度扫描关闭失败"); }

            // This is the last admitted task. The consumer drains all previously
            // accepted work before releasing native streams and callback roots.
            _taskQueue.Add(() =>
            {
                try
                {
                    FreeStreams();
                    NativeMethods.SetCallbacks(null, null);
                    NativeMethods.Shutdown();
                    _playbackEndedNativeCallback = null;
                    _playbackFailedNativeCallback = null;
                }
                catch (Exception ex)
                {
                    _logger.ZLogError(ex, $"音频引擎关闭失败");
                }
                finally { completion.TrySetResult(); }
            });
            _taskQueue.CompleteAdding();
        }

        GC.SuppressFinalize(this);
        return _disposeTask;
    }

    private async Task FinishQueueDisposalAsync(Task nativeCleanup)
    {
        try
        {
            await nativeCleanup.ConfigureAwait(false);
            // Do not dispose the collection while the enumerator still owns it.
            await Task.Run(() => _playbackThread.Join()).ConfigureAwait(false);
            _taskQueue.Dispose();
        }
        catch (Exception ex)
        {
            _logger.ZLogError(ex, $"播放队列关闭失败");
        }
    }
}
