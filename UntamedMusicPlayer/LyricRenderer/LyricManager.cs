using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.UI.Dispatching;
using UntamedMusicPlayer.Helpers;
using UntamedMusicPlayer.Messages;
using UntamedMusicPlayer.Models;
using UntamedMusicPlayer.Playback;
using UntamedMusicPlayer.Services;
using UntamedMusicPlayer.OnlineAPIs.CloudMusicAPI;
using UntamedMusicPlayer.Contracts.Models;

namespace UntamedMusicPlayer.LyricRenderer;

public sealed partial class LyricManager
    : ObservableRecipient,
        IRecipient<FontSizeChangeMessage>,
        IRecipient<LyricOffsetChangeMessage>,
        IDisposable
{
    private readonly DispatcherQueue? _dispatcher = DispatcherQueue.GetForCurrentThread();

    /// <summary>
    /// 拿不到当前线程的调度队列时退回主窗口的: 以前这里直接解引用,
    /// 在没有 UI 线程的路径上一调用就空引用, 第一次点播放就整个流程中断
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
    private long _lyricRequestVersion;
    private CancellationTokenSource? _lyricRequestCancellation;

    /// <summary>
    /// 当前歌词切片在集合中的索引
    /// </summary>
    [ObservableProperty]
    public partial int CurrentLyricIndex { get; set; } = 0;

    /// <summary>
    /// 当前歌词内容
    /// </summary>
    [ObservableProperty]
    public partial string CurrentLyricContent { get; set; } = "";

    /// <summary>
    /// 全局歌词偏移毫秒数，正数表示歌词显示延后，负数表示歌词显示提前
    /// </summary>
    private double _globalLyricOffset = Settings.GlobalLyricOffset;

    /// <summary>
    /// 是否已手动调整（手动调整后将脱离全局偏移控制）
    /// </summary>
    private bool _isManuallyAdjusted = false;

    /// <summary>
    /// 手动调整的歌词偏移毫秒数
    /// </summary>
    private double _manualLyricOffset = 0;

    /// <summary>
    /// 总偏移毫秒数
    /// </summary>
    public double TotalLyricOffset => _isManuallyAdjusted ? _manualLyricOffset : _globalLyricOffset;

    /// <summary>
    /// 歌词偏移显示字符串
    /// </summary>
    [ObservableProperty]
    public partial string LyricAdjustDisplayStr { get; set; } = "0.0s";

    /// <summary>
    /// 当前歌词切片集合
    /// </summary>
    [ObservableProperty]
    public partial List<LyricSlice> CurrentLyricSlices { get; set; } = [];

    public LyricManager(SharedPlaybackState state)
        : base(StrongReferenceMessenger.Default)
    {
        Messenger.Register<FontSizeChangeMessage>(this);
        Messenger.Register<LyricOffsetChangeMessage>(this);
        _state = state;
        _state.PropertyChanged += OnPlaybackStateChanged;
    }

    private void OnPlaybackStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SharedPlaybackState.CurrentSong)) return;
        Interlocked.Increment(ref _lyricRequestVersion);
        CancelRequest(Volatile.Read(ref _lyricRequestCancellation));
        ResetSlices();
    }

    public void Receive(FontSizeChangeMessage message)
    {
        foreach (var slice in CurrentLyricSlices)
        {
            slice.UpdateStyle();
        }
    }

    public void Receive(LyricOffsetChangeMessage message)
    {
        _globalLyricOffset = message.OffsetMilliseconds;
        if (!_isManuallyAdjusted)
        {
            UpdateLyricAdjustDisplay();
        }
    }

    /// <summary>
    /// 获取当前歌曲歌词
    /// </summary>
    public async void GetSongLyric()
    {
        var song = _state.CurrentSong;
        if (song is null) return;
        var requestVersion = Interlocked.Increment(ref _lyricRequestVersion);
        var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var previous = Interlocked.Exchange(ref _lyricRequestCancellation, cancellation);
        CancelRequest(previous);
        var identity = GetSongIdentity(_state.CurrentBriefSong, song);
        try
        {
            var lyric = song.Lyric ?? "";
            if (string.IsNullOrWhiteSpace(lyric))
                lyric = await LyricFetcher.FetchForSongAsync(song, identity, token);
            if (!IsCurrentLyricRequest(requestVersion, identity, song, token)) return;
            if (!string.IsNullOrWhiteSpace(lyric))
                song.Lyric = lyric;
            var slices = await LyricParser.GetLyricSlices(lyric, song.Duration);

            Post(() =>
            {
                if (!IsCurrentLyricRequest(requestVersion, identity, song, token)) return;
                ApplySlices(slices, song.Title);
            });
        }
        catch (OperationCanceledException) { }
        catch
        {
            Post(() =>
            {
                if (IsCurrentLyricRequest(requestVersion, identity, song, token)) ApplySlices([], song.Title);
            });
        }
        finally
        {
            Interlocked.CompareExchange(ref _lyricRequestCancellation, null, cancellation);
            cancellation.Dispose();
        }
    }

    private static void CancelRequest(CancellationTokenSource? cancellation)
    {
        try { cancellation?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private bool IsCurrentLyricRequest(long version, string identity,
        IDetailedSongInfoBase song, CancellationToken token) =>
        !token.IsCancellationRequested
        && version == Volatile.Read(ref _lyricRequestVersion)
        && ReferenceEquals(song, _state.CurrentSong)
        && identity == GetSongIdentity(_state.CurrentBriefSong, song);

    private static string GetSongIdentity(IBriefSongInfoBase? brief,
        IDetailedSongInfoBase song)
    {
        if ((song as BriefCloudOnlineSongInfo ?? brief as BriefCloudOnlineSongInfo) is { } online)
            return online.SourceSlot == 0
                ? $"online:netease:{online.ID}"
                : $"online:source:{online.SourceSlot}:{online.AggregatorSongId}";
        if (!string.IsNullOrWhiteSpace(song.Path))
            return song.IsOnline ? $"online:url:{song.Path}" : $"local:{song.Path}";
        return $"song:{song.Title}|{song.ArtistsStr}|{song.Duration.Ticks}";
    }

    private void ApplySlices(List<LyricSlice> slices, string title)
    {
        CurrentLyricSlices = slices;
        CurrentLyricIndex = 0;
        _isManuallyAdjusted = false;
        _manualLyricOffset = 0;
        UpdateLyricAdjustDisplay();
        if (slices.Count > 0)
        {
            slices[0].IsCurrent = true;
            CurrentLyricContent = slices[0].Content;
        }
        else
        {
            CurrentLyricContent = $"{title}\n{"Lyric_NoLyric".GetLocalized()}";
        }
    }

    /// <summary>
    /// 获取当前歌词切片索引
    /// </summary>
    /// <param name="currentTime"></param>
    /// <returns></returns>
    public int GetCurrentLyricIndex(double currentTime)
    {
        for (var i = 0; i < CurrentLyricSlices.Count; i++)
        {
            if (CurrentLyricSlices[i].StartTime + TotalLyricOffset > currentTime)
            {
                return i > 0 ? i - 1 : 0;
            }
        }
        return CurrentLyricSlices.Count - 1;
    }

    /// <summary>
    /// 更新当前歌词状态
    /// </summary>
    public void UpdateCurrentLyric()
    {
        if (CurrentLyricSlices.Count == 0)
        {
            return;
        }

        var slices = CurrentLyricSlices;
        var requestVersion = Volatile.Read(ref _lyricRequestVersion);
        var newIndex = GetCurrentLyricIndex(_state.CurrentPlayingTime.TotalMilliseconds);
        if (newIndex == CurrentLyricIndex)
        {
            return;
        }

        Post(() =>
        {
            if (requestVersion != Volatile.Read(ref _lyricRequestVersion)
                || !ReferenceEquals(slices, CurrentLyricSlices)) return;
            if (newIndex < 0 || newIndex >= CurrentLyricSlices.Count)
            {
                return;
            }

            if (CurrentLyricIndex >= 0 && CurrentLyricIndex < CurrentLyricSlices.Count)
            {
                CurrentLyricSlices[CurrentLyricIndex].IsCurrent = false;
            }

            var newSlice = CurrentLyricSlices[newIndex];
            newSlice.IsCurrent = true;
            CurrentLyricContent = newSlice.Content;
            CurrentLyricIndex = newIndex;
        });
    }

    public void AddLyricAdjust()
    {
        if (!_isManuallyAdjusted)
        {
            _manualLyricOffset = _globalLyricOffset;
            _isManuallyAdjusted = true;
        }
        _manualLyricOffset += 300;
        UpdateLyricAdjustDisplay();
    }

    public void SubtractLyricAdjust()
    {
        if (!_isManuallyAdjusted)
        {
            _manualLyricOffset = _globalLyricOffset;
            _isManuallyAdjusted = true;
        }
        _manualLyricOffset -= 300;
        UpdateLyricAdjustDisplay();
    }

    private void UpdateLyricAdjustDisplay()
    {
        var total = TotalLyricOffset;
        LyricAdjustDisplayStr =
            total == 0 ? "0.0s" : $"{(total > 0 ? "+" : "-")}{Math.Abs(total) / 1000:F1}s";
    }

    /// <summary>
    /// 重置歌词状态
    /// </summary>
    public void Reset()
    {
        Interlocked.Increment(ref _lyricRequestVersion);
        CancelRequest(Volatile.Read(ref _lyricRequestCancellation));
        ResetSlices();
    }

    private void ResetSlices()
    {
        var version = Volatile.Read(ref _lyricRequestVersion);
        Post(() =>
        {
            if (version != Volatile.Read(ref _lyricRequestVersion)) return;
            CurrentLyricIndex = 0;
            CurrentLyricContent = "";
            _isManuallyAdjusted = false;
            _manualLyricOffset = 0;
            UpdateLyricAdjustDisplay();
            CurrentLyricSlices = [];
        });
    }

    public void Dispose()
    {
        _state.PropertyChanged -= OnPlaybackStateChanged;
        Interlocked.Increment(ref _lyricRequestVersion);
        CancelRequest(Volatile.Read(ref _lyricRequestCancellation));
        Messenger.Unregister<FontSizeChangeMessage>(this);
        Messenger.Unregister<LyricOffsetChangeMessage>(this);
        GC.SuppressFinalize(this);
    }
}
