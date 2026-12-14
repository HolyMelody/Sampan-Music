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
    private readonly CancellationTokenSource _cancellationTokenSource;
    private volatile bool _isDisposed = false;
    private bool _hasLoadedSong = false;
    private double _lastAppliedSpeed = 1.0;
    private long _streamVersion;

    public event Action? PlaybackEnded;
    public event Action? PlaybackFailed;

    public AudioEngine(SharedPlaybackState state)
    {
        _state = state;

        // 初始化任务队列和取消令牌
        _taskQueue = new(new ConcurrentQueue<Action>());
        _cancellationTokenSource = new CancellationTokenSource();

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
        await ExecuteOnPlaybackThreadAsync(InitializeBass);
        _state.PropertyChanged += OnStateChanged;
        InitializeLoudness();
    }

    /// <summary>
    /// 播放线程处理过程
    /// </summary>
    private void PlaybackThreadProc()
    {
        try
        {
            foreach (var task in _taskQueue.GetConsumingEnumerable(_cancellationTokenSource.Token))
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
        if (_isDisposed)
        {
            return Task.CompletedTask;
        }
        if (Thread.CurrentThread == _playbackThread)
        {
            action();
            return Task.CompletedTask;
        }
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _taskQueue.Add(() =>
        {
            try
            {
                action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    /// <summary>
    /// 在播放线程上异步执行操作并等待结果
    /// </summary>
    private Task<T> ExecuteOnPlaybackThreadAsync<T>(Func<T> func)
    {
        if (_isDisposed)
        {
            return Task.FromResult(default(T)!);
        }
        if (Thread.CurrentThread == _playbackThread)
        {
            return Task.FromResult(func());
        }
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _taskQueue.Add(() =>
        {
            try
            {
                var result = func();
                tcs.SetResult(result);
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    /// <summary>
    /// 在播放线程上异步执行异步操作
    /// </summary>
    private Task ExecuteOnPlaybackThreadAsync(Func<Task> func)
    {
        if (_isDisposed)
        {
            return Task.CompletedTask;
        }
        if (Thread.CurrentThread == _playbackThread)
        {
            return func();
        }
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _taskQueue.Add(async () =>
        {
            try
            {
                await func();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    /// <summary>
    /// 在播放线程上异步执行异步操作并等待结果
    /// </summary>
    private Task<T> ExecuteOnPlaybackThreadAsync<T>(Func<Task<T>> func)
    {
        if (_isDisposed)
        {
            return Task.FromResult(default(T)!);
        }
        if (Thread.CurrentThread == _playbackThread)
        {
            return func();
        }
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _taskQueue.Add(async () =>
        {
            try
            {
                var result = await func();
                tcs.SetResult(result);
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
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
    public Task<bool> LoadSongAsync()
    {
        var song = _state.CurrentSong;
        var version = Interlocked.Increment(ref _streamVersion);
        return ExecuteOnPlaybackThreadAsync(() =>
        {
            if (version != Volatile.Read(ref _streamVersion) || !ReferenceEquals(song, _state.CurrentSong)) return false;
            _hasLoadedSong = false;
            if (_state.CurrentSong is null)
            {
                return false;
            }

            ApplyLoudnessForCurrentSong();
            song = _state.CurrentSong;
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
                if (NativeMethods.IsLastErrorBusy())
                {
                    _logger.PlaybackDeviceBusy();
                    return false;
                }
                _logger.ZLogInformation(
                    $"创建Bass流失败, 错误码: {NativeMethods.GetLastError()}, 歌曲: {song.Title}, 在线={song.IsOnline}（流地址已隐藏）"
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
            var crossesBypassBoundary = (Math.Abs(previousSpeed - 1.0) <= 0.001) != (Math.Abs(speed - 1.0) <= 0.001);
            if (crossesBypassBoundary)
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

    private bool LoadCurrentSongOnPlaybackThread()
    {
        Interlocked.Increment(ref _streamVersion);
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
            _logger.ZLogInformation($"倍速切换后重建Bass流失败, 错误码: {NativeMethods.GetLastError()}, 歌曲: {song.Title}");
            return false;
        }

        _hasLoadedSong = true;
        if (song.IsOnline && !cacheHit)
        {
            OnlinePlaybackCache.Prefetch(song, song.Path, AudioQualityService.Level);
        }
        Post(() => _state.TotalPlayingTime = TimeSpan.FromSeconds(totalSeconds));
        return true;
    }

    private (string Path, bool IsOnline, bool CacheHit) ResolvePlaybackSource(UntamedMusicPlayer.Contracts.Models.IDetailedSongInfoBase song)
    {
        if (song.IsOnline && OnlinePlaybackCache.TryGetCachedPath(song, AudioQualityService.Level, out var cachedPath))
            return (cachedPath, false, true);
        return (song.Path, song.IsOnline, false);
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
        if (_hasLoadedSong)
        {
            NativeMethods.SetPositionSeconds(targetSeconds);
            Post(() =>
                _state.CurrentPlayingTime = TimeSpan.FromSeconds(targetSeconds)
            );
        }
    }

    /// <summary>
    /// 均衡器更新排入播放线程，避免在线开流持锁时阻塞 UI。
    /// </summary>
    public void RefreshEqualizer() => _ = ExecuteOnPlaybackThreadAsync(() =>
    {
        try
        {
            var bands = Settings.EqualizerBands;
            NativeMethods.SetEqualizer(
                Settings.IsEqualizerOn ? 1 : 0,
                bands[0],
                bands[1],
                bands[2],
                bands[3],
                bands[4]
            );
        }
        catch (Exception ex)
        {
            _logger.ZLogInformation(ex, $"应用均衡器设置失败");
        }
    });

    public async void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _state.PropertyChanged -= OnStateChanged;
        ShutdownLoudness();

        await ExecuteOnPlaybackThreadAsync(() =>
        {
            FreeStreams();
            NativeMethods.SetCallbacks(null, null);
            NativeMethods.Shutdown();
            _playbackEndedNativeCallback = null;
            _playbackFailedNativeCallback = null;
        });

        _isDisposed = true;

        // 停止播放线程
        _cancellationTokenSource.Cancel();
        _taskQueue.CompleteAdding();

        // 等待线程完成（最多等待2秒）
        if (!_playbackThread.Join(TimeSpan.FromSeconds(2)))
        {
            _logger.ZLogWarning($"播放线程未能在2秒内完成");
        }

        _taskQueue.Dispose();
        _cancellationTokenSource.Dispose();

        GC.SuppressFinalize(this);
    }
}
