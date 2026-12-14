using UntamedMusicPlayer.Services;

namespace UntamedMusicPlayer.Models;

public static partial class Settings
{
    /// <summary>Automatically retain complete online tracks for later playback.</summary>
    public static bool IsOnlineCacheEnabled
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            _localSettingsService.SaveSettingAsync(nameof(IsOnlineCacheEnabled), value);
            ApplyCacheSettings();
        }
    } = true;

    /// <summary>Disk budget for disposable playback cache, separate from downloaded music.</summary>
    public static int OnlineCacheCapacityMb
    {
        get;
        set
        {
            value = Math.Clamp(value, 256, 32768);
            if (field == value) return;
            field = value;
            _localSettingsService.SaveSettingAsync(nameof(OnlineCacheCapacityMb), value);
            ApplyCacheSettings();
        }
    } = 2048;

    private static void ApplyCacheSettings() =>
        OnlinePlaybackCache.Configure(IsOnlineCacheEnabled, OnlineCacheCapacityMb * 1024L * 1024);

    private static async Task InitializeCacheSettingsAsync()
    {
        IsOnlineCacheEnabled = await _localSettingsService.ReadSettingAsync<bool?>(nameof(IsOnlineCacheEnabled)) ?? true;
        var capacity = await _localSettingsService.ReadSettingAsync<int>(nameof(OnlineCacheCapacityMb));
        OnlineCacheCapacityMb = capacity > 0 ? capacity : 2048;
        ApplyCacheSettings();
    }
}
