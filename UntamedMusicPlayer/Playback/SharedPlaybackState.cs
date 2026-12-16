using CommunityToolkit.Mvvm.ComponentModel;
using UntamedMusicPlayer.Contracts.Models;
using UntamedMusicPlayer.Contracts.Services;
using UntamedMusicPlayer.Models;
using Windows.Media.Playback;

namespace UntamedMusicPlayer.Playback;

public sealed partial class SharedPlaybackState : ObservableObject
{
    private readonly ILocalSettingsService _localSettingsService =
        App.GetService<ILocalSettingsService>();

    [ObservableProperty]
    public partial ShuffleState ShuffleMode { get; set; } = ShuffleState.Normal;

    [ObservableProperty]
    public partial RepeatState RepeatMode { get; set; } = RepeatState.NoRepeat;

    [ObservableProperty]
    public partial MediaPlaybackState PlayState { get; set; } = MediaPlaybackState.Paused;

    [ObservableProperty]
    public partial double Volume { get; set; } = 100;

    [ObservableProperty]
    public partial bool IsMute { get; set; } = false;

    [ObservableProperty]
    public partial double Speed { get; set; } = 1.0;

    [ObservableProperty]
    public partial double PitchSemitones { get; set; } = 0.0;

    [ObservableProperty]
    public partial TimeSpan CurrentPlayingTime { get; set; } = TimeSpan.Zero;

    [ObservableProperty]
    public partial TimeSpan TotalPlayingTime { get; set; } = TimeSpan.Zero;

    [ObservableProperty]
    public partial int PlayQueueIndex { get; set; } = -1;

    public int PlayQueueCount { get; set; } = 0;

    [ObservableProperty]
    public partial IBriefSongInfoBase? CurrentBriefSong { get; set; }

    [ObservableProperty]
    public partial IDetailedSongInfoBase? CurrentSong { get; set; }

    /// <summary>
    /// 当前歌曲对象自身字段变化（例如在线封面迟到）后，让界面沿 CurrentSong.Cover 这条路径重新取值。
    /// 接口类型不实现 INotifyPropertyChanged，x:Bind 不会监听对象内部变化，只能由状态对象转发通知。
    /// </summary>
    public void NotifyCurrentSongChanged() => OnPropertyChanged(nameof(CurrentSong));

    public bool IsExclusiveMode { get; set; } = false;

    public async Task LoadStateAsync()
    {
        try
        {
            var shuffleModeName = await _localSettingsService.ReadSettingAsync<string>(
                nameof(ShuffleMode)
            );
            ShuffleMode = Enum.TryParse<ShuffleState>(shuffleModeName, out var cacheShuffleMode)
                ? cacheShuffleMode
                : ShuffleState.Normal;
            var repeatModeName = await _localSettingsService.ReadSettingAsync<string>(
                nameof(RepeatMode)
            );
            RepeatMode = Enum.TryParse<RepeatState>(repeatModeName, out var cacheRepeatMode)
                ? cacheRepeatMode
                : RepeatState.NoRepeat;
            IsMute = await _localSettingsService.ReadSettingAsync<bool>(nameof(IsMute));
            IsExclusiveMode = await _localSettingsService.ReadSettingAsync<bool>(
                nameof(IsExclusiveMode)
            );
            if (Settings.NotFirstUsed)
            {
                Volume = await _localSettingsService.ReadSettingAsync<double>(nameof(Volume));
                var savedSpeed = await _localSettingsService.ReadSettingAsync<double>(nameof(Speed));
                Speed = double.IsFinite(savedSpeed) && savedSpeed >= 0.25 && savedSpeed <= 2 ? savedSpeed : 1;
                var savedPitch = await _localSettingsService.ReadSettingAsync<double>(nameof(PitchSemitones));
                PitchSemitones = double.IsFinite(savedPitch) ? Math.Clamp(savedPitch, -6, 6) : 0;
            }
            else
            {
                Volume = 100;
                Speed = 1.0;
                PitchSemitones = 0.0;
            }
        }
        catch { }
    }

    public async Task SaveStateAsync()
    {
        try
        {
            await _localSettingsService.SaveSettingAsync(nameof(ShuffleMode), $"{ShuffleMode}");
            await _localSettingsService.SaveSettingAsync(nameof(RepeatMode), $"{RepeatMode}");
            await _localSettingsService.SaveSettingAsync(nameof(Volume), Volume);
            await _localSettingsService.SaveSettingAsync(nameof(IsMute), IsMute);
            await _localSettingsService.SaveSettingAsync(nameof(Speed), Speed);
            await _localSettingsService.SaveSettingAsync(nameof(PitchSemitones), PitchSemitones);
        }
        catch { }
    }
}

public enum ShuffleState
{
    /// <summary>
    /// 正常模式
    /// </summary>
    Normal = 0,

    /// <summary>
    /// 随机模式
    /// </summary>
    Shuffled = 1,
}

public enum RepeatState
{
    /// <summary>
    /// 不循环
    /// </summary>
    NoRepeat = 0,

    /// <summary>
    /// 列表循环
    /// </summary>
    RepeatAll = 1,

    /// <summary>
    /// 单曲循环
    /// </summary>
    RepeatOne = 2,
}
