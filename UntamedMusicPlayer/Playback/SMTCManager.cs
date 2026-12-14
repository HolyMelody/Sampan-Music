using System.ComponentModel;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using UntamedMusicPlayer.Contracts.Models;
using UntamedMusicPlayer.Helpers;
using UntamedMusicPlayer.Models;
using UntamedMusicPlayer.OnlineAPIs.CloudMusicAPI;
using Windows.Media;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace UntamedMusicPlayer.Playback;

/// <summary>
/// 系统媒体传输控件管理器
/// </summary>
public sealed partial class SMTCManager : IDisposable
{
    private readonly SharedPlaybackState _state;

    /// <summary>
    /// 用于获取SMTC的临时播放器
    /// </summary>
    private readonly MediaPlayer _tempPlayer = new();

    /// <summary>
    /// 用于SMTC显示封面图片的流
    /// </summary>
    private InMemoryRandomAccessStream? _currentCoverStream;
    private long _coverRequestVersion;
    private bool _isDisposed;

    /// <summary>
    /// SMTC控件
    /// </summary>
    private readonly SystemMediaTransportControls _systemControls;

    /// <summary>
    /// SMTC显示内容更新器
    /// </summary>
    private readonly SystemMediaTransportControlsDisplayUpdater _displayUpdater;

    /// <summary>
    /// SMTC时间线属性
    /// </summary>
    private readonly SystemMediaTransportControlsTimelineProperties _timelineProperties = new();

    /// <summary>
    /// 播放状态变化事件
    /// </summary>
    public event Action<SystemMediaTransportControlsButton>? ButtonPressed;

    /// <summary>
    /// 播放位置更改请求事件
    /// </summary>
    public event Action<TimeSpan>? PlaybackPositionChangeRequested;

    public SMTCManager(SharedPlaybackState state)
    {
        _state = state;
        _systemControls = _tempPlayer.SystemMediaTransportControls;
        _displayUpdater = _systemControls.DisplayUpdater;
        _displayUpdater.Type = MediaPlaybackType.Music;
        _displayUpdater.AppMediaId = "AppDisplayName".GetLocalized();
        _systemControls.IsEnabled = true;
        _systemControls.ButtonPressed += OnSystemControlsButtonPressed;
        _systemControls.PlaybackPositionChangeRequested +=
            OnSystemControlsPlaybackPositionChangeRequested;
        _timelineProperties.StartTime = TimeSpan.Zero;
        _timelineProperties.MinSeekTime = TimeSpan.Zero;

        _state.PropertyChanged += OnStateChanged;
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SharedPlaybackState.CurrentSong))
        {
            Interlocked.Increment(ref _coverRequestVersion);
            var previousStream = _currentCoverStream;
            _currentCoverStream = null;
            _displayUpdater.Thumbnail = RandomAccessStreamReference.CreateFromUri(
                new Uri("ms-appx:///Assets/NoCover.png")
            );
            _displayUpdater.Update();
            previousStream?.Dispose();
        }
        if (
            e.PropertyName
            is nameof(SharedPlaybackState.RepeatMode)
                or nameof(SharedPlaybackState.PlayQueueIndex)
        )
        {
            UpdateButtonState();
        }
    }

    /// <summary>
    /// 系统媒体控制按钮按下事件处理
    /// </summary>
    private void OnSystemControlsButtonPressed(
        SystemMediaTransportControls sender,
        SystemMediaTransportControlsButtonPressedEventArgs args
    )
    {
        App.MainWindow?.DispatcherQueue.TryEnqueue(
            DispatcherQueuePriority.Low,
            () => ButtonPressed?.Invoke(args.Button)
        );
    }

    private void OnSystemControlsPlaybackPositionChangeRequested(
        SystemMediaTransportControls sender,
        PlaybackPositionChangeRequestedEventArgs args
    )
    {
        App.MainWindow?.DispatcherQueue.TryEnqueue(
            DispatcherQueuePriority.Low,
            () => PlaybackPositionChangeRequested?.Invoke(args.RequestedPlaybackPosition)
        );
    }

    /// <summary>
    /// 更新播放状态
    /// </summary>
    /// <param name="playbackStatus">播放状态</param>
    public void UpdatePlaybackStatus(MediaPlaybackStatus playbackStatus) =>
        _systemControls.PlaybackStatus = playbackStatus;

    /// <summary>
    /// 设置按钮是否可用
    /// </summary>
    /// <param name="isPlayEnabled">播放按钮是否可用</param>
    /// <param name="isPauseEnabled">暂停按钮是否可用</param>
    /// <param name="isPreviousEnabled">上一首按钮是否可用</param>
    /// <param name="isNextEnabled">下一首按钮是否可用</param>
    public void SetButtonsEnabled(
        bool isPlayEnabled,
        bool isPauseEnabled,
        bool isPreviousEnabled,
        bool isNextEnabled
    )
    {
        _systemControls.IsPlayEnabled = isPlayEnabled;
        _systemControls.IsPauseEnabled = isPauseEnabled;
        _systemControls.IsPreviousEnabled = isPreviousEnabled;
        _systemControls.IsNextEnabled = isNextEnabled;
    }

    /// <summary>
    /// 更新播放队列信息以计算按钮状态
    /// </summary>
    public void UpdateButtonState()
    {
        var isFirstSong = _state.PlayQueueIndex == 0;
        var isLastSong = _state.PlayQueueIndex == _state.PlayQueueCount - 1;
        var isRepeatOffOrSingle =
            _state.RepeatMode == RepeatState.NoRepeat || _state.RepeatMode == RepeatState.RepeatOne;

        _systemControls.IsPreviousEnabled = !(isFirstSong && isRepeatOffOrSingle);
        _systemControls.IsNextEnabled = !(isLastSong && isRepeatOffOrSingle);
    }

    /// <summary>
    /// 更新媒体信息
    /// </summary>
    public void UpdateMediaInfo()
    {
        _displayUpdater.MusicProperties.Title = _state.CurrentSong!.Title;
        _displayUpdater.MusicProperties.Artist =
            _state.CurrentSong.ArtistsStr == "SongInfo_UnknownArtist".GetLocalized()
                ? ""
                : _state.CurrentSong.ArtistsStr;
        _timelineProperties.MaxSeekTime = _state.TotalPlayingTime;
        _timelineProperties.EndTime = _state.TotalPlayingTime;
    }

    /// <summary>
    /// 设置封面图片
    /// </summary>
    /// <param name="song">当前歌曲</param>
    public async Task SetCoverImageAndUpdateAsync()
    {
        if (_isDisposed) return;
        var song = _state.CurrentSong;
        var requestVersion = Interlocked.Increment(ref _coverRequestVersion);
        var defaultCoverUri = new Uri("ms-appx:///Assets/NoCover.png");
        InMemoryRandomAccessStream? nextStream = null;
        var thumbnail = RandomAccessStreamReference.CreateFromUri(defaultCoverUri);
        try
        {
            byte[]? coverBuffer = song switch
            {
                DetailedCloudOnlineSongInfo cloud => cloud.CoverBuffer,
                DetailedLocalSongInfo local => local.CoverBuffer,
                _ => null,
            };
            if (coverBuffer is { Length: > 0 })
            {
                // Use the exact bytes successfully decoded by the app instead of
                // asking the shell to fetch an authenticated/expiring URL again.
                nextStream = new InMemoryRandomAccessStream();
                await nextStream.WriteAsync(coverBuffer.AsBuffer());
                nextStream.Seek(0);
                thumbnail = RandomAccessStreamReference.CreateFromStream(nextStream);
            }
            else if (song?.IsOnline == true && song.Cover is not null)
            {
                var coverPath = (song as IDetailedOnlineSongInfo)?.CoverPath;
                if (Uri.TryCreate(coverPath, UriKind.Absolute, out var coverUri))
                    thumbnail = RandomAccessStreamReference.CreateFromUri(coverUri);
            }
        }
        catch
        {
            nextStream?.Dispose();
            nextStream = null;
            thumbnail = RandomAccessStreamReference.CreateFromUri(defaultCoverUri);
        }
        if (_isDisposed || requestVersion != Volatile.Read(ref _coverRequestVersion)
            || !ReferenceEquals(song, _state.CurrentSong))
        {
            nextStream?.Dispose();
            return;
        }
        var oldStream = _currentCoverStream;
        try
        {
            _displayUpdater.Thumbnail = thumbnail;
            _displayUpdater.Update();
            _currentCoverStream = nextStream;
            oldStream?.Dispose();
        }
        catch
        {
            // Shell media controls can disappear while a background cover request completes.
            nextStream?.Dispose();
        }
    }

    /// <summary>
    /// 更新时间轴属性
    /// </summary>
    public void UpdateTimelinePosition()
    {
        _timelineProperties.Position = _state.CurrentPlayingTime;
        _systemControls.UpdateTimelineProperties(_timelineProperties);
    }

    public void Dispose()
    {
        _isDisposed = true;
        Interlocked.Increment(ref _coverRequestVersion);
        _systemControls.ButtonPressed -= OnSystemControlsButtonPressed;
        _state.PropertyChanged -= OnStateChanged;
        _currentCoverStream?.Dispose();
        _tempPlayer?.Dispose();
        GC.SuppressFinalize(this);
    }
}
