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
using UntamedMusicPlayer.Helpers;
using UntamedMusicPlayer.LyricRenderer;
using UntamedMusicPlayer.Models;
using UntamedMusicPlayer.Playback;
using Windows.Graphics;
using Windows.Media.Playback;
using WinUIEx;

namespace UntamedMusicPlayer.Views;

/// <summary>
/// 专注模式界面：纯黑胶囊。左侧黑胶即播放 / 暂停，中部两行歌词，歌名降到底部元信息行，
/// 音量、上下曲、右上三键与今日专注都在指针进入时才淡入。桌面歌词已并入这里，不再单独开窗。
/// </summary>
public sealed partial class MiniPlayerWindow : WinUIEx.WindowEx
{
    private const int CapsuleWidthDip = 372;
    private const int CapsuleHeightDip = 110;

    /// <summary>
    /// 专注时长每累计这么多秒落一次盘，避免每秒写设置
    /// </summary>
    private const int FocusPersistInterval = 30;

    private readonly DispatcherTimer _focusTimer;
    /// <summary>
    /// 悬停探测走线程池，不进 UI 线程：把"没变化"的那几百毫秒唤醒全留在后台
    /// </summary>
    private readonly System.Threading.Timer _hoverTimer;
    private volatile bool _hoverActive;
    private IntPtr _hoverHwnd;
    private int _hoverCursorX = int.MinValue;
    private int _hoverCursorY = int.MinValue;
    private RECT _hoverRect;
    private string _todayKey;
    private int _focusSeconds;
    private bool _volumeDragging;

    private bool _dragging;
    private PointInt32 _dragOrigin;
    private int _dragCursorX;
    private int _dragCursorY;
    private bool _spinStarted;
    private bool _hooked;
    private bool _sized;
    private DateTime _lastPlaylistToggle;
    /// <summary>
    /// 主动收起(回主界面 / 收托盘 / 退出)时置位, 用来区分"被系统关掉"
    /// </summary>
    private bool _closingOnPurpose;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern void SwitchToThisWindow(IntPtr hwnd, bool altTab);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(
        uint action,
        uint param,
        ref IntPtr value,
        uint winIni
    );

    private const uint SpiGetForegroundLockTimeout = 0x2000;
    private const uint SpiSetForegroundLockTimeout = 0x2001;
    private const uint SpifSendChange = 0x02;

    /// <summary>
    /// 把岛顶到真前台。主界面一收起，前台就空出来，那一下点击会被系统拿去"激活窗口"用掉，
    /// 表现就是点黑胶没反应。Win32 平时不让后台程序抢前台，这里临时把前台锁超时放开一下，
    /// 顶完立刻恢复原值。
    /// </summary>
    public void ShowAndFocus()
    {
        AppWindow.Show();
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hwnd == IntPtr.Zero)
        {
            Activate();
            return;
        }
        var previous = IntPtr.Zero;
        _ = SystemParametersInfo(SpiGetForegroundLockTimeout, 0, ref previous, 0);
        var zero = IntPtr.Zero;
        _ = SystemParametersInfo(SpiSetForegroundLockTimeout, 0, ref zero, SpifSendChange);
        if (!SetForegroundWindow(hwnd))
        {
            // 前台锁放开后还顶不上，就用系统那个"切到本窗口"的老接口强行切
            SwitchToThisWindow(hwnd, true);
        }
        _ = SystemParametersInfo(SpiSetForegroundLockTimeout, 0, ref previous, SpifSendChange);
        Activate();
    }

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

        // 悬停淡入不挂 PointerEntered：岛长期不激活，那套指针事件在未激活窗口上并不可靠，
        // 漏一次就等于音量、上下曲、三键永远不出现。改成后台轮询光标，状态翻转时才碰 UI。
        _hoverTimer = new System.Threading.Timer(HoverTick, null, 150, 120);

        HookState();
        UpdateText();
        ApplySpin();
        SyncVolumeUi();
        UpdateProgress();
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
        // 悬停轮询在工作线程上跑，句柄必须先在 UI 线程取好，别在线程池里碰 WinRT
        _hoverHwnd = hwnd;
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
            case nameof(SharedPlaybackState.CurrentPlayingTime):
            case nameof(SharedPlaybackState.TotalPlayingTime):
                UpdateProgress();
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
        // 歌名已经从主视觉撤走，降到底部元信息行；中间这点高度全留给两行词
        var artists = song?.ArtistsStr?.Trim();
        if (artists == "SongInfo_UnknownArtist".GetLocalized())
        {
            artists = null;
        }
        var title = song is null
            ? "还没开始播放"
            : string.IsNullOrEmpty(artists)
                ? song.Title
                : $"{song.Title} - {artists}";
        TitleText.Text = title;

        var songTitle = song?.Title ?? title;
        var (current, next) = GetLyricLines(Data.LyricManager, songTitle);

        if (current is null)
        {
            SubText.Text = song is null ? "点击唱片开始播放" : "暂无歌词";
            SubTextNext.Text = "";
            // 占位文案不该跟真的歌词一样抢眼，压小一档、压暗一档，空的下一句也让出高度
            SubText.FontSize = 12;
            SubText.Opacity = 0.6;
            SubTextNext.Visibility = Visibility.Collapsed;
            return;
        }

        SubText.FontSize = 16;
        SubText.Opacity = 1;
        SubTextNext.Visibility = Visibility.Visible;
        SubText.Text = current;
        SubTextNext.Text = next ?? "";
    }

    /// <summary>
    /// 取当前句与下一句：从当前切片索引往后找，跳过空行与制作信息，
    /// 以及文本和上一句完全相同的切片——两行出现一模一样的词，根因就在这里，不是渲染问题。
    /// </summary>
    private static (string? Current, string? Next) GetLyricLines(
        LyricManager? manager,
        string songTitle
    )
    {
        var slices = manager?.CurrentLyricSlices;
        if (manager is null || slices is null || slices.Count == 0)
        {
            return (null, null);
        }

        var start = manager.CurrentLyricIndex;
        if (start < 0 || start >= slices.Count)
        {
            start = 0;
        }

        string? current = null;
        string? next = null;
        for (var i = start; i < slices.Count; i++)
        {
            var line = CleanLyricLine(slices[i].Content, songTitle);
            if (line is null || string.Equals(line, current, StringComparison.Ordinal))
            {
                continue;
            }
            if (current is null)
            {
                current = line;
                continue;
            }
            next = line;
            break;
        }
        return (current, next);
    }

    /// <summary>
    /// 单行歌词清洗：多行取最后一行，"歌名"/"歌名 - 歌手"这种重复行与"词：xxx"这种制作信息都不要。
    /// </summary>
    private static string? CleanLyricLine(string? raw, string songTitle)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }
        var lines = raw.Split(
            '\n',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        );
        if (lines.Length == 0)
        {
            return null;
        }
        var line = lines[^1];
        if (
            string.Equals(line, songTitle, StringComparison.Ordinal)
            || (songTitle.Length > 0 && line.StartsWith(songTitle + " - ", StringComparison.Ordinal))
            || IsLyricMeta(line)
            || IsLyricPureSymbol(line)
        )
        {
            return null;
        }
        return line;
    }

    /// <summary>
    /// "-"、"……"、"——"这种只有标点的行，不是歌词。
    /// </summary>
    private static bool IsLyricPureSymbol(string line)
    {
        foreach (var c in line)
        {
            if (char.IsLetterOrDigit(c))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// 冒号前出现这些词，基本就是制作信息 / 宣传信息，不是歌词。
    /// </summary>
    private static readonly string[] LyricMetaKeywords =
    [
        "作词", "作曲", "编曲", "词", "曲", "原唱", "翻唱", "和声", "伴唱", "配唱", "演唱",
        "制作", "监制", "出品", "发行", "策划", "统筹", "录音", "混音", "母带", "后期", "编辑",
        "美工", "美术", "视觉", "设计", "海报", "摄影", "字幕", "特效", "动画", "剪辑",
        "吉他", "贝斯", "鼓", "键盘", "钢琴", "弦乐", "小提琴", "大提琴", "二胡", "古筝", "琵琶", "笛", "箫", "口琴",
        "封面", "插画", "文案", "校对", "翻译", "鸣谢", "感谢", "版权", "声明",
        "微博", "b站", "抖音", "快手", "小红书", "公众号", "网易云", "QQ音乐", "酷狗", "视频号", "音乐人", "巡演",
    ];

    /// <summary>
    /// 判断是不是"词：xxx""作编曲原唱：xxx"这种信息行（不是歌词）。
    /// </summary>
    private static bool IsLyricMeta(string line)
    {
        var colon = line.IndexOfAny(['：', ':']);
        if (colon < 1 || colon > 10)
        {
            return false;
        }
        var head = line[..colon].Trim().TrimStart('[').Trim();
        return head.Length <= 10
            && Array.Exists(LyricMetaKeywords, k => head.Contains(k, StringComparison.OrdinalIgnoreCase));
    }

    private void ApplySpin()
    {
        var playing = Data.PlayState.PlayState is MediaPlaybackState.Playing;
        PlayGlyphIcon.Glyph = playing ? "\uE769" : "\uE768";
        // 唱臂：播放时压在盘上，暂停 / 没放歌时抬起来
        ArmRotate.Angle = playing ? -2 : -30;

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
        RenderVolume(Data.PlayState.Volume);
        UpdateVolumeIcon();
    }

    /// <summary>
    /// 按百分比画填充和圆钮：轨道两端各留 6px，圆钮压在填充末端，不会被容器切掉一半。
    /// </summary>
    private void RenderVolume(double percent)
    {
        var width = VolumeBar.ActualWidth;
        if (width <= 0)
        {
            return;
        }
        var clamped = Math.Clamp(percent, 0, 100);
        var trackLeft = 6.0;
        var trackWidth = Math.Max(0, width - 12);
        var filled = trackWidth * (clamped / 100.0);
        VolumeFill.Margin = new Thickness(trackLeft, 0, 0, 0);
        VolumeFill.Width = filled;
        VolumeKnob.Margin = new Thickness(
            Math.Clamp(trackLeft + filled - 5, 0, Math.Max(0, width - 10)),
            0,
            0,
            0
        );
    }

    private void UpdateVolumeIcon()
    {
        var muted = Data.PlayState.IsMute || Data.PlayState.Volume <= 0;
        VolumeIcon.Glyph = muted ? "\uE74F" : "\uE767";
    }

    private void VolumeBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        RenderVolume(Data.PlayState.Volume);
    }

    private void VolumeBar_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _volumeDragging = true;
        VolumeBar.CapturePointer(e.Pointer);
        SetVolumeFromPoint(e.GetCurrentPoint(VolumeBar).Position.X);
        e.Handled = true;
    }

    private void VolumeBar_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_volumeDragging)
        {
            return;
        }
        SetVolumeFromPoint(e.GetCurrentPoint(VolumeBar).Position.X);
        e.Handled = true;
    }

    private void VolumeBar_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_volumeDragging)
        {
            return;
        }
        _volumeDragging = false;
        VolumeBar.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void SetVolumeFromPoint(double x)
    {
        var width = VolumeBar.ActualWidth;
        if (width <= 0)
        {
            return;
        }
        var trackLeft = 6.0;
        var trackWidth = Math.Max(1, width - 12);
        var percent = Math.Clamp((x - trackLeft) / trackWidth * 100.0, 0, 100);
        Data.PlayState.Volume = percent;
        RenderVolume(percent);
        UpdateVolumeIcon();
    }

    /// <summary>
    /// 底部中间那格：当前进度 / 总时长。
    /// </summary>
    private void UpdateProgress()
    {
        var state = Data.PlayState;
        ProgressText.Text = $"{Clock(state.CurrentPlayingTime)} / {Clock(state.TotalPlayingTime)}";
    }

    private static string Clock(TimeSpan value)
    {
        var total = (int)Math.Max(0, value.TotalSeconds);
        var hours = total / 3600;
        var minutes = (total % 3600) / 60;
        var seconds = total % 60;
        return hours > 0 ? $"{hours}:{minutes:D2}:{seconds:D2}" : $"{minutes}:{seconds:D2}";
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
        FocusText.Text = $"专注 {_focusSeconds / 60} 分";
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
        Data.MusicPlayer.PlayNextSongKeeping();
    }

    /// <summary>
    /// 左上角 ≡ ：在胶囊里就地铺出当前播放队列，点哪首切哪首。
    /// 用岛内面板而不是 Flyout —— 样式完全跟着胶囊走，也不会被系统白菜单和弹层激活状态绊住。
    /// 指针按下就切，不依赖 Click（这个无边框窗口的首次点击常常只用来激活窗口）。
    /// </summary>
    private void Playlist_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        ToggleQueuePanel();
    }

    private void Playlist_Click(object sender, RoutedEventArgs e)
    {
        // PointerPressed 已经切过了，这里只是兜底，别让同一次点击把面板又关回去
        if ((DateTime.UtcNow - _lastPlaylistToggle).TotalMilliseconds < 600)
        {
            return;
        }
        ToggleQueuePanel();
    }

    private void ToggleQueuePanel()
    {
        _lastPlaylistToggle = DateTime.UtcNow;
        if (QueuePanel.Visibility == Visibility.Visible)
        {
            QueuePanel.Visibility = Visibility.Collapsed;
            return;
        }
        BuildQueuePanel();
        QueuePanel.Visibility = Visibility.Visible;
    }

    private void QueueClose_Click(object sender, RoutedEventArgs e)
    {
        QueuePanel.Visibility = Visibility.Collapsed;
    }

    private void BuildQueuePanel()
    {
        var queue = Data.PlayQueueManager.CurrentQueue;
        QueueTitle.Text = queue.Count > 0 ? $"播放列表 · {queue.Count} 首" : "播放列表";
        QueueList.Children.Clear();

        if (queue.Count == 0)
        {
            QueueList.Children.Add(new TextBlock
            {
                Text = "队列里还没有歌，先去音乐库点一首",
                FontSize = 12,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x7C, 0x84, 0x98)),
                Margin = new Thickness(6),
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        for (var i = 0; i < queue.Count; i++)
        {
            QueueList.Children.Add(BuildQueueRow(i, queue[i], i == Data.PlayState.PlayQueueIndex));
        }
    }

    /// <summary>
    /// 队列里的一行：序号 + 歌名 - 歌手，播放中那首用米色标出来。
    /// </summary>
    private Button BuildQueueRow(int index, IndexedPlayQueueSong item, bool current)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var number = new TextBlock
        {
            Text = (index + 1).ToString(CultureInfo.InvariantCulture),
            FontSize = 11,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x74, 0x7C, 0x8E)),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var artists = item.Song.ArtistsStr?.Trim();
        if (artists == "SongInfo_UnknownArtist".GetLocalized())
        {
            artists = null;
        }
        var title = new TextBlock
        {
            Text = string.IsNullOrEmpty(artists)
                ? item.Song.Title
                : $"{item.Song.Title} - {artists}",
            FontSize = 12,
            Foreground = new SolidColorBrush(
                current
                    ? Windows.UI.Color.FromArgb(0xFF, 0xD9, 0xC6, 0xA5)
                    : Windows.UI.Color.FromArgb(0xFF, 0xE6, 0xE8, 0xEE)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(number, 0);
        Grid.SetColumn(title, 1);
        row.Children.Add(number);
        row.Children.Add(title);

        var button = new Button
        {
            Content = row,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x00, 0x00, 0x00, 0x00)),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Style = (Style)RootGrid.Resources["FlatIconButton"],
        };
        button.Click += (_, _) =>
        {
            QueuePanel.Visibility = Visibility.Collapsed;
            try
            {
                Data.MusicPlayer.PlaySongByIndexedInfo(item);
            }
            catch
            {
                // 这首打不开就保持原来的播放，不要在岛上弹错误
            }
        };
        return button;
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

    internal void RestoreMain()
    {
        _closingOnPurpose = true;
        PersistFocus();
        PersistPosition();
        // 走主窗那条统一出口：它会把"上次停在主界面"写回去，并把前台顶到主窗
        Data.MainWindow?.ExitFocusMode();
        Close();
    }

    /// <summary>
    /// 收进托盘：主窗口不显示，岛也收起，只留托盘图标，播放不中断。
    /// </summary>
    private void Tray_Click(object sender, RoutedEventArgs e)
    {
        _closingOnPurpose = true;
        PersistFocus();
        PersistPosition();
        Data.MainWindow?.AppWindow.Hide();
        Close();
    }

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        _closingOnPurpose = true;
        PersistFocus();
        Data.MainWindow?.RequestExitFromIsland();
    }

    /// <summary>
    /// 线程池里看一眼光标：没动就直接返回，一次 tick 只有一次 GetCursorPos；
    /// 只有进出状态真的翻转时才把动作丢回 UI 线程。
    /// </summary>
    private void HoverTick(object? state)
    {
        if (!GetCursorPos(out var p))
        {
            return;
        }

        if (_hoverHwnd == IntPtr.Zero || !GetWindowRect(_hoverHwnd, out var rect))
        {
            return;
        }

        // 光标和窗口都没动才算真没变化。岛被拖着走时光标可以一动不动地停在原处，
        // 只看光标会漏掉"窗口挪到光标底下"这一次翻转
        var sameSpot =
            p.X == _hoverCursorX
            && p.Y == _hoverCursorY
            && rect.Left == _hoverRect.Left
            && rect.Top == _hoverRect.Top
            && rect.Right == _hoverRect.Right
            && rect.Bottom == _hoverRect.Bottom;
        _hoverCursorX = p.X;
        _hoverCursorY = p.Y;
        _hoverRect = rect;
        if (sameSpot)
        {
            return;
        }

        var inside =
            p.X > rect.Left && p.X < rect.Right && p.Y > rect.Top && p.Y < rect.Bottom;
        if (inside == _hoverActive)
        {
            return;
        }

        _hoverActive = inside;
        DispatcherQueue?.TryEnqueue(() =>
        {
            PlayGlyph.Opacity = inside ? 0.9 : 0;
            ShowHoverChrome(inside);
        });
    }

    /// <summary>
    /// 音量、上下曲、右上三键、今日专注平时不占视线，指针进岛才淡入；出岛立刻退场。
    /// 底行那一格是歌名与专注时长互换：静置看歌名（独占整行），悬停看专注，字数都不会被挤断。
    /// </summary>
    private void ShowHoverChrome(bool show)
    {
        TitleText.Opacity = show ? 0 : 1;
        FocusText.Opacity = show ? 1 : 0;

        // 上下曲静置时连宽度一起收掉，歌名才能用到右边那 41px；收起后也不再是无形的点击热区
        TrackButtons.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        TrackButtons.Opacity = show ? 1 : 0;

        VolumeRow.Opacity = show ? 1 : 0;
        WindowButtons.Opacity = show ? 1 : 0;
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
        _hoverTimer.Dispose();
        PersistFocus();
        UnhookState();
        VinylSpin.Stop();
        PersistPosition();
        Data.MiniPlayerWindow = null;
        // 被 Alt+F4 或系统关掉: 把主界面放回来, 否则程序看起来凭空消失
        if (!_closingOnPurpose && Data.MainWindow is not null)
        {
            Data.MainWindow.AppWindow.Show();
            Data.MainWindow.Activate();
        }
    }
}
