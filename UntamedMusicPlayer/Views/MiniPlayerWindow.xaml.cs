using System;
using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using UntamedMusicPlayer.LyricRenderer;
using UntamedMusicPlayer.Models;
using UntamedMusicPlayer.Playback;
using Windows.Graphics;
using Windows.Media.Playback;
using WinUIEx;

namespace UntamedMusicPlayer.Views;

/// <summary>
/// 专注模式界面：纯黑胶囊。左侧黑胶即播放 / 暂停，右上角退出 / 收托盘 / 回主界面，
/// 中部音量，底部今日专注时长与上一曲下一曲。桌面歌词已并入这里，不再单独开窗。
/// </summary>
public sealed partial class MiniPlayerWindow : WinUIEx.WindowEx
{
    private const int CapsuleWidthDip = 344;
    private const int CapsuleHeightDip = 140;

    /// <summary>
    /// 专注时长每累计这么多秒落一次盘，避免每秒写设置
    /// </summary>
    private const int FocusPersistInterval = 30;

    private readonly DispatcherTimer _focusTimer;
    private string _todayKey;
    private int _focusSeconds;
    private bool _syncVolume;

    private bool _dragging;
    private PointInt32 _dragOrigin;
    private int _dragCursorX;
    private int _dragCursorY;
    private bool _spinStarted;
    private bool _hooked;
    private bool _sized;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    public MiniPlayerWindow()
    {
        Title = "专注模式";
        ExtendsContentIntoTitleBar = false;
        InitializeComponent();

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }

        AppWindow.IsShownInSwitchers = false;
        // 窗体本身全透明, 圆角与底色全部由 XAML 画, 这样四角是抗锯齿的
        SystemBackdrop = new TransparentTintBackdrop();

        // 窗口尺寸必须等窗口落到显示器上、拿到真实 DPI 之后再算, 否则 150% 缩放下会算小
        RootGrid.Loaded += OnRootLoaded;

        _todayKey = LocalTodayKey();
        _focusSeconds = string.Equals(Settings.IslandFocusDate, _todayKey, StringComparison.Ordinal)
            ? Settings.IslandFocusSeconds
            : 0;

        _focusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _focusTimer.Tick += FocusTimer_Tick;
        _focusTimer.Start();

        HookState();
        UpdateText();
        ApplySpin();
        SyncVolumeUi();
        UpdateFocusText();
    }

    private static string LocalTodayKey() =>
        DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= OnRootLoaded;
        ApplySizeAndPlace();
    }

    private void ApplySizeAndPlace()
    {
        if (_sized)
        {
            return;
        }
        _sized = true;

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var scale = GetDpiForWindow(hwnd) / 96.0;
        if (scale <= 0)
        {
            scale = 1.0;
        }
        var w = (int)Math.Round(CapsuleWidthDip * scale);
        var h = (int)Math.Round(CapsuleHeightDip * scale);
        AppWindow.Resize(new SizeInt32(w, h));

        RestorePosition(scale, w, h);
    }

    private void RestorePosition(double scale, int w, int h)
    {
        var nx = Settings.IslandX;
        var ny = Settings.IslandY;
        var area = DisplayArea.Primary.WorkArea;

        if (!Settings.HasIslandPosition)
        {
            AppWindow.Move(new PointInt32(area.X + (area.Width - w) / 2, area.Y + 8));
            return;
        }

        // 上次可能在别的分辨率/别的显示器上拖的, 钳到当前屏内, 免得跑到屏幕外看不见
        var x = (int)Math.Clamp(nx, area.X, area.X + Math.Max(0, area.Width - w));
        var y = (int)Math.Clamp(ny, area.Y, area.Y + Math.Max(0, area.Height - h));
        AppWindow.Move(new PointInt32(x, y));
    }

    private void HookState()
    {
        if (_hooked)
        {
            return;
        }
        _hooked = true;
        Data.PlayState.PropertyChanged += State_PropertyChanged;
        Data.LyricManager.PropertyChanged += Lyric_PropertyChanged;
    }

    private void UnhookState()
    {
        if (!_hooked)
        {
            return;
        }
        _hooked = false;
        Data.PlayState.PropertyChanged -= State_PropertyChanged;
        Data.LyricManager.PropertyChanged -= Lyric_PropertyChanged;
    }

    private void State_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SharedPlaybackState.PlayState):
                ApplySpin();
                break;
            case nameof(SharedPlaybackState.CurrentSong):
                UpdateText();
                Breath();
                break;
            case nameof(SharedPlaybackState.Volume):
            case nameof(SharedPlaybackState.IsMute):
                SyncVolumeUi();
                break;
        }
    }

    private void Lyric_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LyricManager.CurrentLyricContent))
        {
            UpdateText();
        }
    }

    private void UpdateText()
    {
        var song = Data.PlayState.CurrentSong;
        // 空间就这点, 不摆应用名与歌手前缀: 上面歌名, 下面歌词, 没歌词时退成歌手
        TitleText.Text = song?.Title ?? "载着我到山河间穿行";

        var lyric = Data.LyricManager?.CurrentLyricContent?.Trim();
        SubText.Text = !string.IsNullOrWhiteSpace(lyric)
            ? lyric
            : song?.ArtistAndAlbumStr ?? "点击黑胶开始播放";
    }

    private void ApplySpin()
    {
        var playing = Data.PlayState.PlayState is MediaPlaybackState.Playing;
        PlayGlyphIcon.Glyph = playing ? "\uE769" : "\uE768";

        if (playing)
        {
            if (!_spinStarted)
            {
                VinylSpin.Begin();
                _spinStarted = true;
            }
            else
            {
                VinylSpin.Resume();
            }
        }
        else if (_spinStarted)
        {
            VinylSpin.Pause();
        }
    }

    private void Breath()
    {
        BreathStory.Stop();
        BreathStory.Begin();
    }

    private void SyncVolumeUi()
    {
        _syncVolume = true;
        VolumeSlider.Value = Math.Clamp(Data.PlayState.Volume, 0, 100);
        _syncVolume = false;
        UpdateVolumeIcon();
    }

    private void UpdateVolumeIcon()
    {
        var muted = Data.PlayState.IsMute || Data.PlayState.Volume <= 0;
        VolumeIcon.Glyph = muted ? "\uE74F" : "\uE767";
    }

    private void VolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncVolume)
        {
            return;
        }
        Data.PlayState.Volume = e.NewValue;
        UpdateVolumeIcon();
    }

    private void FocusTimer_Tick(object? sender, object e)
    {
        var today = LocalTodayKey();
        if (!string.Equals(_todayKey, today, StringComparison.Ordinal))
        {
            // 跨天归零：只算今天坐在这儿听的时间
            _todayKey = today;
            _focusSeconds = 0;
            Settings.IslandFocusDate = today;
            Settings.IslandFocusSeconds = 0;
            UpdateFocusText();
        }

        if (Data.PlayState?.PlayState is MediaPlaybackState.Playing)
        {
            _focusSeconds++;
            if (_focusSeconds % FocusPersistInterval == 0)
            {
                PersistFocus();
            }
            UpdateFocusText();
        }
    }

    private void UpdateFocusText()
    {
        FocusText.Text = $"Today Focus: {_focusSeconds / 60} min";
    }

    private void PersistFocus()
    {
        Settings.IslandFocusDate = _todayKey;
        Settings.IslandFocusSeconds = _focusSeconds;
    }

    private void Vinyl_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        Data.MusicPlayer.PlayPauseUpdate();
    }

    private void Previous_Click(object sender, RoutedEventArgs e)
    {
        Data.MusicPlayer.PlayPreviousSong();
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        Data.MusicPlayer.PlayNextSong();
    }

    /// <summary>
    /// 左上角预留：就地列出所有播放列表。
    /// </summary>
    private async void Playlist_Click(object sender, RoutedEventArgs e)
    {
        if (!Data.PlaylistLibrary.HasLoaded)
        {
            try
            {
                await Data.PlaylistLibrary.LoadLibraryAsync();
            }
            catch
            {
                // 播放列表读不出来时什么都不做, 不要弹错误打断正在放的歌
                return;
            }
        }

        var playlists = Data.PlaylistLibrary.Playlists;
        var flyout = new MenuFlyout();

        if (playlists.Count == 0)
        {
            flyout.Items.Add(new MenuFlyoutItem { Text = "还没有播放列表", IsEnabled = false });
        }
        else
        {
            foreach (var info in playlists)
            {
                var item = new MenuFlyoutItem
                {
                    Text = $"{info.Name}　{info.SongList.Count} 首",
                    Icon = new FontIcon
                    {
                        FontFamily = new FontFamily("Segoe MDL2 Assets"),
                        Glyph = info.IsFavorites ? "\uE735" : "\uE8FD",
                    },
                };
                var captured = info;
                item.Click += (_, _) => PlayPlaylist(captured);
                flyout.Items.Add(item);
            }
        }

        flyout.ShowAt((FrameworkElement)sender);
    }

    private void PlayPlaylist(PlaylistInfo info)
    {
        var songs = info.GetAllSongs();
        if (songs.Length == 0)
        {
            return;
        }
        try
        {
            Data.PlayQueueManager.SetNormalPlayQueue($"Playlist:{info.Name}", songs);
            Data.MusicPlayer.PlaySongByIndexedInfo(Data.PlayQueueManager.CurrentQueue[0]);
        }
        catch
        {
            // 换队列失败时保持原来的播放不动
        }
    }

    private void Capsule_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement src && IsInsideButton(src))
        {
            return;
        }
        GetCursorPos(out var p);
        _dragCursorX = p.X;
        _dragCursorY = p.Y;
        _dragOrigin = AppWindow.Position;
        _dragging = Capsule.CapturePointer(e.Pointer);
    }

    private static bool IsInsideButton(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is ButtonBase || node is Slider)
            {
                return true;
            }
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private void Capsule_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }
        GetCursorPos(out var p);
        AppWindow.Move(
            new PointInt32(
                _dragOrigin.X + (p.X - _dragCursorX),
                _dragOrigin.Y + (p.Y - _dragCursorY)
            )
        );
    }

    private void Capsule_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _dragging = false;
        Capsule.ReleasePointerCapture(e.Pointer);
        PersistPosition();
    }

    private void PersistPosition()
    {
        var pos = AppWindow.Position;
        Settings.IslandPositionSaved = true;
        Settings.IslandX = pos.X;
        Settings.IslandY = pos.Y;
    }

    /// <summary>
    /// 切回正常模式：显示主窗口，专注模式收起来。
    /// </summary>
    private void RestoreMain_Click(object sender, RoutedEventArgs e)
    {
        RestoreMain();
    }

    private void RestoreMain()
    {
        PersistFocus();
        if (Data.MainWindow is not null)
        {
            Data.MainWindow.AppWindow.Show();
            Data.MainWindow.Activate();
        }
        Close();
    }

    /// <summary>
    /// 收进托盘：主窗口不显示，岛也收起，只留托盘图标，播放不中断。
    /// </summary>
    private void Tray_Click(object sender, RoutedEventArgs e)
    {
        PersistFocus();
        PersistPosition();
        Data.MainWindow?.AppWindow.Hide();
        Close();
    }

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        PersistFocus();
        Data.MainWindow?.RequestExitFromIsland();
    }

    private void Capsule_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        PlayGlyph.Opacity = 0.9;
    }

    private void Capsule_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        PlayGlyph.Opacity = 0;
    }

    private void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            e.Handled = true;
            RestoreMain();
        }
    }

    private void Window_Closed(object sender, WindowEventArgs args)
    {
        _focusTimer.Stop();
        _focusTimer.Tick -= FocusTimer_Tick;
        PersistFocus();
        UnhookState();
        VinylSpin.Stop();
        PersistPosition();
        Data.MiniPlayerWindow = null;
    }
}
