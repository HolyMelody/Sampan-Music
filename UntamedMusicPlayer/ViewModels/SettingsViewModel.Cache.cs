using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UntamedMusicPlayer.Helpers;
using UntamedMusicPlayer.Models;
using UntamedMusicPlayer.Services;

namespace UntamedMusicPlayer.ViewModels;

public sealed partial class SettingsViewModel
{
    [ObservableProperty]
    public partial bool IsOnlineCacheEnabled { get; set; } = Settings.IsOnlineCacheEnabled;

    partial void OnIsOnlineCacheEnabledChanged(bool value) => Settings.IsOnlineCacheEnabled = value;

    [ObservableProperty]
    public partial double OnlineCacheCapacityMb { get; set; } = Settings.OnlineCacheCapacityMb;

    partial void OnOnlineCacheCapacityMbChanged(double value)
    {
        if (!double.IsFinite(value)) return;
        Settings.OnlineCacheCapacityMb = (int)Math.Round(Math.Clamp(value, 256, 32768));
    }

    [ObservableProperty]
    public partial string OnlineCacheUsage { get; set; } = "";

    [ObservableProperty]
    public partial bool IsCacheManagementEnabled { get; set; } = true;

    public async void RefreshOnlineCacheButton_Click(object sender, RoutedEventArgs args) => await RefreshOnlineCacheAsync();

    public async Task RefreshOnlineCacheAsync()
    {
        if (!IsCacheManagementEnabled) return;
        IsCacheManagementEnabled = false;
        try { UpdateCacheUsage(await OnlinePlaybackCache.GetUsageAsync()); }
        catch { OnlineCacheUsage = "Settings_OnlineCacheUnavailable".GetLocalized(); }
        finally { IsCacheManagementEnabled = true; }
    }

    public async void ClearOnlineCacheButton_Click(object sender, RoutedEventArgs args)
    {
        if (!IsCacheManagementEnabled || sender is not FrameworkElement element) return;
        IsCacheManagementEnabled = false;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = element.XamlRoot,
                Style = Application.Current.Resources["NormalContentDialogStyle"] as Style,
                RequestedTheme = ThemeSelectorService.IsDarkTheme ? ElementTheme.Dark : ElementTheme.Light,
                Title = "Settings_OnlineCacheClearTitle".GetLocalized(),
                Content = "Settings_OnlineCacheClearDescription".GetLocalized(),
                PrimaryButtonText = "Settings_OnlineCacheClear.Content".GetLocalized(),
                CloseButtonText = "Settings_OnlineCacheCancel".GetLocalized(),
                DefaultButton = ContentDialogButton.Close,
            };
            dialog.EnableLightDismiss();
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                UpdateCacheUsage(await OnlinePlaybackCache.ClearAsync());
        }
        catch { OnlineCacheUsage = "Settings_OnlineCacheUnavailable".GetLocalized(); }
        finally { IsCacheManagementEnabled = true; }
    }

    private void UpdateCacheUsage(OnlinePlaybackCache.CacheUsage usage)
    {
        var size = usage.CompletedBytes >= 1024L * 1024 * 1024
            ? $"{usage.CompletedBytes / (1024d * 1024 * 1024):0.##} GB"
            : $"{usage.CompletedBytes / (1024d * 1024):0.#} MB";
        OnlineCacheUsage = "Settings_OnlineCacheUsage".GetLocalized()
            .Replace("{size}", size)
            .Replace("{count}", usage.CompletedFiles.ToString())
            .Replace("{pending}", usage.PendingDownloads.ToString());
        if (usage.UnavailableFiles > 0)
            OnlineCacheUsage += " " + "Settings_OnlineCacheUnavailable".GetLocalized();
    }
}
