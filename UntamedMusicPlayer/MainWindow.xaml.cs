using System.ComponentModel;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Composition;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using UntamedMusicPlayer.Contracts.Services;
using UntamedMusicPlayer.Helpers;
using UntamedMusicPlayer.Messages;
using UntamedMusicPlayer.Models;
using UntamedMusicPlayer.Playback;
using UntamedMusicPlayer.Services;
using UntamedMusicPlayer.ViewModels;
using UntamedMusicPlayer.Views;
using Windows.Foundation;
using Windows.Media.Playback;
using Windows.System;
using WinRT.Interop;
using WinUIEx;
using ZLogger;

namespace UntamedMusicPlayer;

public sealed partial class MainWindow : WindowEx, IRecipient<LogMessage>
{
    private readonly ILogger _logger = LoggingService.CreateLogger<MainWindow>();
    private readonly InfoBarManager? _infoBarManager;
    private bool _isClosingWorkDone;
    private bool _isExitRequested;
    private TrayIcon? _trayIcon;
    private nint _trayIconHandle;
    private Timer? _playBarHideTimer;
    private bool _playBarTimerEnabled = false;
    private bool _isPlayBarHidden = false;
    private Timer? _cursorHideTimer;
    private bool _cursorTimerEnabled = false;
    private bool _isCursorHidden = false;
    private readonly Visual _rootPlayBarVisual;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _shellFrameMarginAnimationTimer;
    private DateTimeOffset _shellFrameMarginAnimationStart;
    private double _shellFrameMarginFrom;
    private double _shellFrameMarginTo;
    private double _shellFrameMarginAnimationDuration;
    private Point? _lastPointerPosition;
    private const double MOUSE_MOVE_THRESHOLD = 15.0;
    private const double PLAY_BAR_HEIGHT = 98.0;
    private string _appTitle = string.Empty;

    // 热键 ID
    private const int HOTKEY_ID_VOLUME_UP = 1;
    private const int HOTKEY_ID_VOLUME_DOWN = 2;

    private nint _windowHandle;
    private nint _oldWndProc;

    // 必须保持委托引用防止 GC 回收
    private readonly WndProcDelegate _wndProcDelegate;

    public MainWindow()
    {
        InitializeComponent();
        Data.MainWindow = this;

        AppWindow.SetTaskbarIcon(Path.Combine(AppContext.BaseDirectory, "Assets/AppIcon/Icon.ico"));
        AppWindow.SetTitleBarIcon(
            Path.Combine(AppContext.BaseDirectory, "Assets/AppIcon/Icon.ico")
        );
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets/AppIcon/Icon.ico"));
        Title = "AppDisplayName".GetLocalized();
        _appTitle = Title;
        if (Data.PlayState is not null)
        {
            Data.PlayState.PropertyChanged += PlayState_PropertyChanged;
        }
        ExtendsContentIntoTitleBar = true;

        ShellFrame.Navigate(typeof(ShellPage));

        // 初始化InfoBar管理器
        _infoBarManager = new InfoBarManager(
            ErrorInfoBar,
            SendFeedbackButton,
            ShowInfoBarStoryboard,
            HideInfoBarStoryboard
        );

        // 注册日志消息接收
        StrongReferenceMessenger.Default.Register(this);

        ErrorInfoBar.Translation += new Vector3(0, 0, 40);

        _rootPlayBarVisual = ElementCompositionPreview.GetElementVisual(RootPlayBar);
        ElementCompositionPreview.SetIsTranslationEnabled(RootPlayBar, true);
        RootPlayBar.Translation = Vector3.Zero;
        RootPlayBar.Opacity = 1;

        // 注册AppWindow.Closing事件来处理窗口关闭
        AppWindow.Closing += AppWindow_Closing;

        // 托盘图标：关闭按钮只收进托盘，退出走托盘菜单
        InitTrayIcon();

        // 注册全局键盘和指针事件（用于ESC键和鼠标侧键导航）
        RootGrid.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnGlobalKeyDown), true);
        RootGrid.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(OnGlobalPointerPressed),
            true
        );

        // 创建委托并保持引用（防止被 GC 回收）
        _wndProcDelegate = NewWindowProc;

        // 注册系统级全局热键
        Activated += MainWindow_Activated;

        Data.RootPlayBarViewModel?.PropertyChanged += OnRootPlayBarChanged;
    }

    /// <summary>
    /// 标题栏跟着正在播放的歌走：曲名 · Sampan Music
    /// </summary>
    private void PlayState_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SharedPlaybackState.CurrentSong))
        {
            DispatcherQueue.TryEnqueue(UpdateWindowTitle);
        }
    }

    private void UpdateWindowTitle()
    {
        var songTitle = Data.PlayState?.CurrentSong?.Title;
        Title = string.IsNullOrWhiteSpace(songTitle) ? _appTitle : $"{songTitle} · {_appTitle}";
    }

    private void OnRootPlayBarChanged(object? sender, PropertyChangedEventArgs e)    {
        if (
            Settings.IsAutoHidePlaybackControlBar
            && e.PropertyName
                is nameof(RootPlayBarViewModel.IsDetail)
                    or nameof(RootPlayBarViewModel.IsFullScreen)
        )
        {
            if (Data.RootPlayBarViewModel!.IsDetail && Data.RootPlayBarViewModel.IsFullScreen)
            {
                RootGrid.PointerMoved += RootGrid_PointerMoved;
            }
            else
            {
                RootGrid.PointerMoved -= RootGrid_PointerMoved;
                if (_isPlayBarHidden)
                {
                    AnimateShellFrameBottomMargin(PLAY_BAR_HEIGHT, 300);
                    AnimatePlayBarVisibility(true, 300);
                    _isPlayBarHidden = false;
                    StopPlayBarTimer();
                }

                if (_isCursorHidden)
                {
                    RootGrid.SetCursorVisibility(true);
                    _isCursorHidden = false;
                }
                StopCursorTimer();
            }
        }
    }

    private void RootGrid_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var pointerPoint = e.GetCurrentPoint(RootGrid);
        var position = pointerPoint.Position;

        if (_lastPointerPosition.HasValue)
        {
            var deltaX = position.X - _lastPointerPosition.Value.X;
            var deltaY = position.Y - _lastPointerPosition.Value.Y;
            var distance = Math.Sqrt((deltaX * deltaX) + (deltaY * deltaY));

            if (distance < MOUSE_MOVE_THRESHOLD)
            {
                return;
            }
        }

        _lastPointerPosition = position;

        // 移动后显示鼠标
        if (_isCursorHidden)
        {
            RootGrid.SetCursorVisibility(true);
            _isCursorHidden = false;
        }
        StopCursorTimer();

        var height = RootGrid.ActualHeight;

        if (position.Y > height - PLAY_BAR_HEIGHT)
        {
            if (_isPlayBarHidden)
            {
                AnimateShellFrameBottomMargin(PLAY_BAR_HEIGHT, 300);
                AnimatePlayBarVisibility(true, 300);
                _isPlayBarHidden = false;
            }
            StopPlayBarTimer();
        }
        else if (!_isPlayBarHidden) // 鼠标离开了底部，开始定时器
        {
            StartPlayBarTimer();
        }

        // 鼠标自动隐藏逻辑：position.Y >= 33 && position.Y <= height - PLAY_BAR_HEIGHT
        if (position.Y >= 33 && position.Y <= height - PLAY_BAR_HEIGHT)
        {
            StartCursorTimer();
        }
    }

    private void PlayBarHideTimerTick(object? state)
    {
        StopPlayBarTimer();
        DispatcherQueue.TryEnqueue(
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () =>
            {
                if (
                    Data.RootPlayBarViewModel!.IsDetail
                    && Data.RootPlayBarViewModel.IsFullScreen
                    && !_isPlayBarHidden
                )
                {
                    AnimateShellFrameBottomMargin(0, 600);
                    AnimatePlayBarVisibility(false, 600);
                    _isPlayBarHidden = true;
                }
            }
        );
    }

    private void StartPlayBarTimer()
    {
        if (!_playBarTimerEnabled)
        {
            _playBarHideTimer ??= new Timer(
                PlayBarHideTimerTick,
                null,
                Timeout.Infinite,
                Timeout.Infinite
            );
            _playBarHideTimer.Change(TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
            _playBarTimerEnabled = true;
        }
    }

    private void StopPlayBarTimer()
    {
        if (_playBarTimerEnabled)
        {
            _playBarHideTimer?.Dispose();
            _playBarHideTimer = null;
            _playBarTimerEnabled = false;
        }
    }

    private void CursorHideTimerTick(object? state)
    {
        StopCursorTimer();
        if (
            Data.RootPlayBarViewModel!.IsDetail
            && Data.RootPlayBarViewModel.IsFullScreen
            && !_isCursorHidden
        )
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                RootGrid.SetCursorVisibility(false);
                _isCursorHidden = true;
            });
        }
    }

    private void StartCursorTimer()
    {
        if (!_cursorTimerEnabled)
        {
            _cursorHideTimer ??= new Timer(
                CursorHideTimerTick,
                null,
                Timeout.Infinite,
                Timeout.Infinite
            );
            _cursorHideTimer.Change(TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
            _cursorTimerEnabled = true;
        }
    }

    private void StopCursorTimer()
    {
        if (_cursorTimerEnabled)
        {
            _cursorHideTimer?.Dispose();
            _cursorHideTimer = null;
            _cursorTimerEnabled = false;
        }
    }

    private void AnimateShellFrameBottomMargin(double targetBottom, double durationMs)
    {
        var currentBottom = ShellFrame.Margin.Bottom;
        if (Math.Abs(currentBottom - targetBottom) < 0.1)
        {
            ShellFrame.Margin = new Thickness(0, 0, 0, targetBottom);
            return;
        }

        _shellFrameMarginAnimationTimer ??= DispatcherQueue.CreateTimer();
        _shellFrameMarginAnimationTimer.Stop();
        _shellFrameMarginAnimationTimer.Interval = TimeSpan.FromMilliseconds(16);
        _shellFrameMarginAnimationTimer.Tick -= ShellFrameMarginAnimationTick;
        _shellFrameMarginAnimationTimer.Tick += ShellFrameMarginAnimationTick;

        _shellFrameMarginFrom = currentBottom;
        _shellFrameMarginTo = targetBottom;
        _shellFrameMarginAnimationDuration = durationMs;
        _shellFrameMarginAnimationStart = DateTimeOffset.Now;

        _shellFrameMarginAnimationTimer.Start();
    }

    private void ShellFrameMarginAnimationTick(
        Microsoft.UI.Dispatching.DispatcherQueueTimer sender,
        object args
    )
    {
        var elapsedMs = (DateTimeOffset.Now - _shellFrameMarginAnimationStart).TotalMilliseconds;
        var progress = Math.Clamp(elapsedMs / _shellFrameMarginAnimationDuration, 0d, 1d);

        // 显示 (To > From): EaseOut (1 - (1-x)^3)
        // 隐藏 (To < From): EaseIn (x^3)
        var easedProgress =
            _shellFrameMarginTo > _shellFrameMarginFrom
                ? 1 - Math.Pow(1 - progress, 3)
                : Math.Pow(progress, 3);

        var currentBottom =
            _shellFrameMarginFrom + ((_shellFrameMarginTo - _shellFrameMarginFrom) * easedProgress);
        ShellFrame.Margin = new Thickness(0, 0, 0, currentBottom);

        if (progress >= 1)
        {
            sender.Stop();
            sender.Tick -= ShellFrameMarginAnimationTick;
            ShellFrame.Margin = new Thickness(0, 0, 0, _shellFrameMarginTo);
        }
    }

    private void AnimatePlayBarVisibility(bool isVisible, double durationMs)
    {
        var targetY = isVisible ? 0f : (float)PLAY_BAR_HEIGHT;
        var targetOpacity = isVisible ? 1f : 0f;

        _rootPlayBarVisual.StopAnimation("Translation.Y");
        _rootPlayBarVisual.StopAnimation("Opacity");

        var compositor = _rootPlayBarVisual.Compositor;
        var easing = isVisible
            ? compositor.CreateCubicBezierEasingFunction(new Vector2(0f, 0f), new Vector2(0.2f, 1f))
            : compositor.CreateCubicBezierEasingFunction(
                new Vector2(0.4f, 0f),
                new Vector2(1f, 1f)
            );

        var slideAnimation = compositor.CreateScalarKeyFrameAnimation();
        slideAnimation.InsertKeyFrame(1f, targetY, easing);
        slideAnimation.Duration = TimeSpan.FromMilliseconds(durationMs);

        var opacityAnimation = compositor.CreateScalarKeyFrameAnimation();
        opacityAnimation.InsertKeyFrame(1f, targetOpacity, easing);
        opacityAnimation.Duration = TimeSpan.FromMilliseconds(durationMs);

        _rootPlayBarVisual.StartAnimation("Translation.Y", slideAnimation);
        _rootPlayBarVisual.StartAnimation("Opacity", opacityAnimation);
    }

    /// <summary>
    /// 窗口激活时注册全局热键
    /// </summary>
    private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        Activated -= MainWindow_Activated; // 只在第一次激活时注册
        _windowHandle = WindowNative.GetWindowHandle(this); // 获取窗口句柄
        SubclassWindow(); // 子类化窗口以接收 WM_HOTKEY 消息
        RegisterGlobalHotKeys(); // 注册全局热键
        _ = RestoreLastModeAsync(); // 上次停在专注模式就直接回到岛上
    }

    /// <summary>
    /// 记住上次用的是哪个界面：上次在专注模式，这次启动也直接进岛。
    /// </summary>
    private async Task RestoreLastModeAsync()
    {
        await Task.Delay(2500);
        // 设置服务这套是异步二次编码的，启动这一瞬间不一定读到位，直接看盘上那份更稳
        if (!ReadIslandLastModeFromDisk() || Data.MiniPlayerWindow is not null)
        {
            return;
        }
        try
        {
            Data.MiniPlayerWindow = new Views.MiniPlayerWindow();
            Data.MiniPlayerWindow.ShowAndFocus();
            EnterFocusMode();
        }
        catch (Exception ex)
        {
            _logger.ZLogInformation($"恢复专注模式失败: {ex.Message}");
            ExitFocusMode();
        }
    }

    /// <summary>
    /// 直接从设置文件里看上次是不是停在专注模式（"IslandLastMode":"true"）。
    /// </summary>
    private static bool ReadIslandLastModeFromDisk()
    {
        try
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "UntamedMusicPlayer",
                "ApplicationData",
                "LocalSettings.json"
            );
            if (!File.Exists(path))
            {
                return false;
            }
            var text = File.ReadAllText(path);
            return text.Contains("\"IslandLastMode\":\"true\"", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    // 窗口过程委托
    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    /// <summary>
    /// 子类化窗口以拦截消息
    /// </summary>
    private void SubclassWindow()
    {
        const int GWL_WNDPROC = -4;
        var newWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate); // 使用保存的委托引用
        _oldWndProc = ExternFunction.SetWindowLong(_windowHandle, GWL_WNDPROC, newWndProc); // 替换窗口过程
    }

    /// <summary>
    /// 新的窗口过程，用于拦截 WM_HOTKEY 消息
    /// </summary>
    private nint NewWindowProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == ExternFunction.WM_HOTKEY)
        {
            var hotkeyId = wParam.ToInt32();
            DispatcherQueue.TryEnqueue(() => // 在 UI 线程上处理热键
            {
                switch (hotkeyId)
                {
                    case HOTKEY_ID_VOLUME_UP: // Alt + Up: 增加音量
                        var currentVolumeUp = Data.PlayState.Volume;
                        Data.PlayState.Volume = Math.Min(100, currentVolumeUp + 5);
                        break;
                    case HOTKEY_ID_VOLUME_DOWN: // Alt + Down: 减少音量
                        var currentVolumeDown = Data.PlayState.Volume;
                        Data.PlayState.Volume = Math.Max(0, currentVolumeDown - 5);
                        break;
                }
            });
            return nint.Zero;
        }
        return ExternFunction.CallWindowProc(_oldWndProc, hWnd, msg, wParam, lParam); // 调用原始窗口过程
    }

    /// <summary>
    /// 注册系统级全局热键
    /// </summary>
    private void RegisterGlobalHotKeys()
    {
        try
        {
            // 注册 Alt + Up (增加音量)
            var success1 = ExternFunction.RegisterHotKey(
                _windowHandle,
                HOTKEY_ID_VOLUME_UP,
                ExternFunction.MOD_ALT,
                ExternFunction.VK_UP
            );

            // 注册 Alt + Down (减少音量)
            var success2 = ExternFunction.RegisterHotKey(
                _windowHandle,
                HOTKEY_ID_VOLUME_DOWN,
                ExternFunction.MOD_ALT,
                ExternFunction.VK_DOWN
            );

            if (!success1 || !success2)
            {
                _logger.ZLogWarning($"注册全局热键失败。上: {success1}, 下: {success2}");
            }
        }
        catch (Exception ex)
        {
            _logger.ZLogWarning(ex, $"注册全局热键时出错");
        }
    }

    /// <summary>
    /// 注销系统级全局热键
    /// </summary>
    private void UnregisterGlobalHotKeys()
    {
        if (_windowHandle != nint.Zero)
        {
            ExternFunction.UnregisterHotKey(_windowHandle, HOTKEY_ID_VOLUME_UP);
            ExternFunction.UnregisterHotKey(_windowHandle, HOTKEY_ID_VOLUME_DOWN);
        }
    }

    /// <summary>
    /// 处理全局键盘按键事件（ESC键返回，Alt+上/下键调音量）
    /// </summary>
    private void OnGlobalKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape) // ESC 键返回
        {
            if (Data.RootPlayBarViewModel?.IsDetail == true)
            {
                Data.RootPlayBarViewModel.DetailModeUpdate();
            }
            else
            {
                Data.ShellPage?.GoBack();
            }
            e.Handled = true;
            return;
        }

        // 正在输入框里打字时, 空格/方向键要留给输入
        if (IsTextInputFocused())
        {
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Space: // 空格: 播放/暂停
                Data.MusicPlayer.PlayPauseUpdate();
                e.Handled = true;
                break;
            case VirtualKey.Left: // 左: 后退 5 秒
                Data.MusicPlayer.SeekBySeconds(-5);
                e.Handled = true;
                break;
            case VirtualKey.Right: // 右: 前进 5 秒
                Data.MusicPlayer.SeekBySeconds(5);
                e.Handled = true;
                break;
            case VirtualKey.Up: // 上: 音量 +5
                Data.PlayState.Volume = Math.Min(100, Data.PlayState.Volume + 5);
                e.Handled = true;
                break;
            case VirtualKey.Down: // 下: 音量 -5
                Data.PlayState.Volume = Math.Max(0, Data.PlayState.Volume - 5);
                e.Handled = true;
                break;
        }
    }

    /// <summary>
    /// 当前焦点是否落在文本输入控件里
    /// </summary>
    private bool IsTextInputFocused()
    {
        var focused = FocusManager.GetFocusedElement(RootGrid.XamlRoot);
        while (focused is DependencyObject dep)
        {
            if (dep is TextBox or RichEditBox or PasswordBox)
            {
                return true;
            }
            focused = VisualTreeHelper.GetParent(dep);
        }
        return false;
    }

    /// <summary>
    /// 处理全局鼠标按键事件（侧键返回）
    /// </summary>
    private void OnGlobalPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var properties = e.GetCurrentPoint(RootGrid).Properties;
        if (properties.IsXButton1Pressed)
        {
            if (Data.RootPlayBarViewModel?.IsDetail == true)
            {
                Data.RootPlayBarViewModel.DetailModeUpdate();
            }
            else
            {
                Data.ShellPage?.GoBack();
            }
            e.Handled = true;
        }
    }

    /// <summary>
    /// 接收日志消息并在InfoBar中显示
    /// </summary>
    /// <param name="message">日志消息</param>
    public void Receive(LogMessage message)
    {
        // 只处理Error和Critical级别的日志
        if (message.Level >= LogLevel.Error)
        {
            // 确保在UI线程上执行
            DispatcherQueue.TryEnqueue(() =>
            {
                _infoBarManager?.ShowMessage(message);
            });
        }
    }

    /// <summary>
    /// 获取导航页(ShellFrame)
    /// </summary>
    /// <returns></returns>
    public Frame GetShellFrame()
    {
        return ShellFrame;
    }

    public Grid GetBackgroundGrid()
    {
        return BackgroundGrid;
    }

    /// <summary>
    /// 托盘图标与右键菜单。关闭按钮只隐藏窗口，音乐继续放；退出必须走菜单。
    /// </summary>
    private void InitTrayIcon()
    {
        try
        {
            var exePath =
                Environment.ProcessPath
                ?? Path.Combine(AppContext.BaseDirectory, "SampanMusic.exe");
            _ = TrayIconNative.ExtractIconEx(exePath, 0, out var largeIcon, out var smallIcon, 1);
            var iconHandle = smallIcon != nint.Zero ? smallIcon : largeIcon;
            if (iconHandle == nint.Zero)
            {
                // exe 资源里没取到，就借 Shell 的图标缓存（桌面看到的那个图标）
                var fileInfo = new TrayIconNative.SHFILEINFO();
                _ = TrayIconNative.SHGetFileInfo(
                    exePath,
                    0,
                    ref fileInfo,
                    (uint)Marshal.SizeOf<TrayIconNative.SHFILEINFO>(),
                    TrayIconNative.SHGFI_ICON | TrayIconNative.SHGFI_SMALLICON
                );
                iconHandle = fileInfo.hIcon;
            }
            if (iconHandle == nint.Zero)
            {
                _logger.ZLogWarning($"托盘图标: 无法从程序自身提取图标");
                return;
            }
            _trayIconHandle = iconHandle;
            _trayIcon = new TrayIcon(1, new IconId((ulong)iconHandle), Data.AppDisplayName);
            _trayIcon.Selected += (_, _) => ShowWindowFromTray();
            _trayIcon.LeftDoubleClick += (_, _) => ShowWindowFromTray();
            _trayIcon.ContextMenu += (_, _) => ShowTrayContextMenu();
            _trayIcon.IsVisible = true;
        }
        catch (Exception ex)
        {
            _logger.ZLogInformation(ex, $"初始化托盘图标失败");
        }
    }

    /// <summary>
    /// 托盘右键菜单：用 Win32 原生弹出菜单，不依赖 WinUIEx 的 flyout。
    /// WinUIEx 2.9 只有在 Shell_NotifyIconGetRect 返回 S_OK 时才显示菜单，
    /// 而图标被系统收进任务栏"隐藏图标"溢出区时该调用返回 S_FALSE(1)，右键就什么都不出来。
    /// </summary>
    private void ShowTrayContextMenu()
    {
        nint menu = TrayIconNative.CreatePopupMenu();
        if (menu == nint.Zero)
        {
            return;
        }
        try
        {
            var isPlaying = Data.PlayState.PlayState == MediaPlaybackState.Playing;
            _ = TrayIconNative.AppendMenu(
                menu,
                TrayIconNative.MF_STRING,
                1,
                Settings.IslandLastMode ? "回到专注模式" : "显示主窗口"
            );
            _ = TrayIconNative.AppendMenu(
                menu,
                TrayIconNative.MF_STRING,
                2,
                Settings.IslandLastMode ? "切换到主界面" : "切换到专注模式"
            );
            _ = TrayIconNative.AppendMenu(menu, TrayIconNative.MF_SEPARATOR, 0, null);
            _ = TrayIconNative.AppendMenu(menu, TrayIconNative.MF_STRING, 3, "上一曲");
            _ = TrayIconNative.AppendMenu(menu, TrayIconNative.MF_STRING, 4, isPlaying ? "暂停" : "播放");
            _ = TrayIconNative.AppendMenu(menu, TrayIconNative.MF_STRING, 5, "下一曲");
            _ = TrayIconNative.AppendMenu(menu, TrayIconNative.MF_SEPARATOR, 0, null);
            _ = TrayIconNative.AppendMenu(menu, TrayIconNative.MF_STRING, 6, "退出飞舟");

            if (!TrayIconNative.GetCursorPos(out var pt))
            {
                return;
            }
            var owner = TrayIconNative.FindTrayWindow(_windowHandle);
            if (owner == nint.Zero)
            {
                owner = _windowHandle;
            }
            _ = TrayIconNative.SetForegroundWindow(owner);
            var command = TrayIconNative.TrackPopupMenuEx(
                menu,
                TrayIconNative.TPM_RETURNCMD | TrayIconNative.TPM_RIGHTBUTTON,
                pt.X,
                pt.Y,
                owner,
                nint.Zero
            );
            _ = TrayIconNative.PostMessage(owner, TrayIconNative.WM_NULL, 0, 0);
            if (command > 0)
            {
                DispatcherQueue.TryEnqueue(() => HandleTrayMenuCommand(command));
            }
        }
        catch (Exception ex)
        {
            _logger.ZLogInformation(ex, $"托盘右键菜单失败");
        }
        finally
        {
            _ = TrayIconNative.DestroyMenu(menu);
        }
    }

    private void HandleTrayMenuCommand(int command)
    {
        switch (command)
        {
            case 1:
                ShowWindowFromTray();
                break;
            case 2:
                SwitchSurface();
                break;
            case 3:
                Data.MusicPlayer.PlayPreviousSong();
                break;
            case 4:
                Data.MusicPlayer.PlayPauseUpdate();
                break;
            case 5:
                Data.MusicPlayer.PlayNextSong();
                break;
            case 6:
                ExitFromTray("tray-menu-exit");
                break;
        }
    }

    /// <summary>
    /// 托盘图标只是把"上次用的那个界面"还回来，不替用户换模式：
    /// 上次停在专注模式，点图标就回岛；上次在主界面，点图标就回主界面。
    /// 想换模式走右键菜单里的"切换模式"。
    /// </summary>
    private void ShowWindowFromTray()
    {
        _logger.ZLogInformation($"托盘恢复: lastMode={Settings.IslandLastMode}, islandOpen={Data.MiniPlayerWindow is not null}");
        if (Settings.IslandLastMode)
        {
            try
            {
                Data.MiniPlayerWindow ??= new Views.MiniPlayerWindow();
                Data.MiniPlayerWindow.ShowAndFocus();
                EnterFocusMode();
                return;
            }
            catch (Exception ex)
            {
                _logger.ZLogInformation($"托盘恢复专注模式失败: {ex.Message}");
                Data.MiniPlayerWindow = null;
                ExitFocusMode();
                return;
            }
        }
        this.Show();
        this.Activate();
    }

    /// <summary>
    /// 显式切换模式：主界面 ⇄ 专注模式。托盘右键菜单里那一项。
    /// </summary>
    private void SwitchSurface()
    {
        _logger.ZLogInformation($"切换模式: from={(Settings.IslandLastMode ? "Focus" : "Main")}");
        if (Settings.IslandLastMode)
        {
            if (Data.MiniPlayerWindow is not null)
            {
                Data.MiniPlayerWindow.RestoreMain();
            }
            else
            {
                ExitFocusMode();
            }
            return;
        }
        try
        {
            Data.MiniPlayerWindow ??= new Views.MiniPlayerWindow();
            Data.MiniPlayerWindow.ShowAndFocus();
            EnterFocusMode();
        }
        catch (Exception ex)
        {
            _logger.ZLogInformation($"切换到专注模式失败: {ex.Message}");
            ExitFocusMode();
        }
    }

    private void ExitFromTray(string reason = "tray-exit-requested")
    {
        if (_isExitRequested) return;
        CrashDiagnostics.Mark(reason);
        CrashDiagnostics.Mark("exit-requested");
        _isExitRequested = true;
        _ = QuitAsync();
    }

    /// <summary>
    /// 退出：先把状态存盘（最多等 2.5 秒），然后直接结束进程。
    /// 不再依赖窗口关闭事件链 —— 网络流正在拉的时候那条链会卡在等待里，进程留在后台没有窗口。
    /// </summary>
    private async Task QuitAsync()
    {
        try
        {
            await Task.WhenAny(
                Task.WhenAll(Data.MusicPlayer.SaveStateAsync(), Data.PlaylistLibrary.SaveLibraryAsync()),
                Task.Delay(2500)
            );
        }
        catch (Exception ex)
        {
            _logger.ZLogInformation($"退出前保存数据失败: {ex.Message}");
        }
        // Release the output endpoint before terminating; retain a bound when a
        // network open is still occupying the serialized playback queue.
        var audioCleanup = Data.MusicPlayer.DisposeAsync();
        var completed = await Task.WhenAny(audioCleanup, Task.Delay(3000));
        CrashDiagnostics.Mark(completed == audioCleanup ? "audio-cleanup-complete" : "audio-cleanup-timeout");
        CrashDiagnostics.Mark("explicit-process-exit");
        Environment.Exit(0);
    }

    /// <summary>
    /// 专注模式右上角的退出键：走和托盘"退出飞舟"完全同一条收尾路径。
    /// </summary>
    internal void RequestExitFromIsland()
    {
        Data.MiniPlayerWindow?.Close();
        ExitFromTray("island-exit-requested");
    }

    /// <summary>
    /// 进入专注模式：主界面收起，只留灵动岛。
    /// </summary>
    internal void EnterFocusMode()
    {
        Settings.IslandLastMode = true;
        AppWindow.Hide();
    }

    /// <summary>
    /// 从专注模式回到主界面。
    /// </summary>
    [DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(
        uint action,
        uint param,
        ref IntPtr value,
        uint winIni
    );

    internal void ExitFocusMode()
    {
        Settings.IslandLastMode = false;
        AppWindow.Show();
        if (_windowHandle != 0)
        {
            // 临时放开前台锁再顶一次：从岛上退回来的时候前台是空的，
            // 不这么顶，用户回主界面点第一下播放条也会被系统拿去激活窗口
            var previous = IntPtr.Zero;
            _ = SystemParametersInfo(0x2000, 0, ref previous, 0);
            var zero = IntPtr.Zero;
            _ = SystemParametersInfo(0x2001, 0, ref zero, 0x02);
            ExternFunction.SetForegroundWindow((nint)_windowHandle);
            _ = SystemParametersInfo(0x2001, 0, ref previous, 0x02);
        }
        Activate();
    }

    /// <summary>
    /// 处理AppWindow关闭请求 - 在窗口实际关闭前处理数据保存
    /// </summary>
    /// <param name="sender"></param>
    /// <param name="args"></param>
    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_isClosingWorkDone)
        {
            return;
        }

        // 关闭按钮 = 收进托盘，播放不中断
        if (!_isExitRequested)
        {
            args.Cancel = true;
            sender.Hide();
            return;
        }

        try
        {
            args.Cancel = true;
            sender.Hide(); // 立即隐藏窗口，提升视觉响应
            // 网络流正在拉的时候 Pause 可能一直等不来, 退出不能因此卡死
            await Task.WhenAny(Data.MusicPlayer.Pause(), Task.Delay(1500));
            Data.MiniPlayerWindow?.Close(); // 立即关闭灵动岛
            if (Data.ImageViewerWindows is not null) // 立即关闭图片查看器
            {
                foreach (var window in Data.ImageViewerWindows.Values)
                {
                    window.Dispose();
                }
            }

            Settings.NotFirstUsed = true;
            // 并行执行保存以缩短退出后的存活时间；同样留个上限，超时也照常退出
            await Task.WhenAny(
                Task.WhenAll(Data.MusicPlayer.SaveStateAsync(), Data.PlaylistLibrary.SaveLibraryAsync()),
                Task.Delay(3000)
            );
        }
        catch (Exception ex)
        {
            _logger.ZLogInformation(ex, $"保存应用程序数据失败");
        }
        finally
        {
            PerformFinalCleanup();
            _isClosingWorkDone = true;
            Close(); // 此时真正触发关闭
        }
    }

    /// <summary>
    /// 空格 = 播放 / 暂停；输入框里还按空格就照常打空格
    /// </summary>
    private void RootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Space)
        {
            return;
        }
        if (
            e.OriginalSource
            is Microsoft.UI.Xaml.Controls.TextBox
                or Microsoft.UI.Xaml.Controls.AutoSuggestBox
                or Microsoft.UI.Xaml.Controls.RichEditBox
                or Microsoft.UI.Xaml.Controls.PasswordBox
        )
        {
            return;
        }
        e.Handled = true;
        Data.MusicPlayer.PlayPauseUpdate();
    }

    /// <summary>
    /// 窗口关闭时的工作
    /// </summary>
    /// <param name="sender"></param>
    /// <param name="args"></param>
    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        CrashDiagnostics.Mark("window-closed");
        LoggingService.Shutdown();
    }

    private void PerformFinalCleanup()
    {
        try
        {
            Data.MusicPlayer.Dispose();
            UnregisterGlobalHotKeys();

            _trayIcon?.Dispose();
            _trayIcon = null;
            if (_trayIconHandle != nint.Zero)
            {
                _ = TrayIconNative.DestroyIcon(_trayIconHandle);
                _trayIconHandle = nint.Zero;
            }

            RootGrid.RemoveHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnGlobalKeyDown));
            RootGrid.RemoveHandler(
                UIElement.PointerPressedEvent,
                new PointerEventHandler(OnGlobalPointerPressed)
            );

            StrongReferenceMessenger.Default.Unregister<LogMessage>(this);
            _infoBarManager?.Dispose();

            App.GetService<IMaterialSelectorService>().Dispose();
            App.GetService<IDynamicBackgroundService>().Dispose();
            _playBarHideTimer?.Dispose();
            _cursorHideTimer?.Dispose();
            if (_isCursorHidden)
            {
                RootGrid.SetCursorVisibility(true);
            }
            _shellFrameMarginAnimationTimer?.Stop();
            _shellFrameMarginAnimationTimer?.Tick -= ShellFrameMarginAnimationTick;
            _shellFrameMarginAnimationTimer = null;
            Data.RootPlayBarViewModel?.PropertyChanged -= OnRootPlayBarChanged;
            if (Data.PlayState is not null)
            {
                Data.PlayState.PropertyChanged -= PlayState_PropertyChanged;
            }
        }
        catch (Exception ex)
        {
            _logger.ZLogInformation(ex, $"后期清理资源失败");
        }
    }
}



