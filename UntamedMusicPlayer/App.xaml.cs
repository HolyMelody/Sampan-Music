using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;
using UntamedMusicPlayer.Activation;
using UntamedMusicPlayer.Contracts.Services;
using UntamedMusicPlayer.Helpers;
using UntamedMusicPlayer.Models;
using UntamedMusicPlayer.OnlineAPIs.Aggregator;
using UntamedMusicPlayer.OnlineAPIs.CloudMusicAPI;
using UntamedMusicPlayer.Services;
using UntamedMusicPlayer.ViewModels;
using WinUIEx;
using ZLogger;

namespace UntamedMusicPlayer;

public sealed partial class App : Application
{
    // The .NET Generic Host provides dependency injection, configuration, logging, and other services.
    // https://docs.microsoft.com/dotnet/core/extensions/generic-host
    // https://docs.microsoft.com/dotnet/core/extensions/dependency-injection
    // https://docs.microsoft.com/dotnet/core/extensions/configuration
    // https://docs.microsoft.com/dotnet/core/extensions/logging

    // 应用程序级日志记录器
    private static readonly ILogger<App> _logger = LoggingService.CreateLogger<App>();

    public IHost Host { get; }
    public static WindowEx? MainWindow { get; set; }

    // 单实例：双开会抢独占模式音频设备（错误码 46）并互相打断设置文件写入。
    private static Mutex? _singleInstanceMutex;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    public static T GetService<T>()
        where T : class
    {
        if ((Current as App)!.Host.Services.GetService(typeof(T)) is not T service)
        {
            throw new ArgumentException(
                $"{typeof(T)} 需要在 App.xaml.cs 的 ConfigureServices 中注册"
            );
        }

        return service;
    }

    public App()
    {
        // 让第二个实例在初始化引擎之前就退出，避免独占音频设备冲突与设置文件写坏。
        _singleInstanceMutex = new Mutex(true, @"Local\SampanMusic.SingleInstance", out var isFirstInstance);
        if (!isFirstInstance)
        {
            MessageBoxW(IntPtr.Zero,
                "Sampan Music 已经在运行。请使用已打开的窗口；若看不到它，请在任务栏托盘里找一下。",
                "Sampan Music", 0x40);
            Environment.Exit(0);
            return;
        }
        CrashDiagnostics.Initialize();
        UnhandledException += (_, args) =>
            CrashDiagnostics.RecordException("winui-unhandled", args.Exception);
        InitializeComponent();

        // 初始化日志服务（必须在任何日志记录之前）
        LoggingService.Initialize();

        // 初始化 MemoryPack 格式化器（用于 AOT 支持）
        MemoryPackAotHelper.RegisterFormatters();

        Host = Microsoft
            .Extensions.Hosting.Host.CreateDefaultBuilder()
            .UseContentRoot(AppContext.BaseDirectory)
            .ConfigureServices(
                (context, services) => //注册服务信息
                {
                    // 日志服务注册
                    services.AddSingleton(_ => LoggingService.LoggerFactory);
                    services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));

                    // Other Activation Handlers
                    services.AddTransient<IActivationHandler, AppNotificationActivationHandler>();
                    services.AddTransient<IActivationHandler, FileActivationHandler>();

                    // Services
                    services.AddSingleton<IAppNotificationService, AppNotificationService>();
                    services.AddSingleton<ILocalSettingsService, LocalSettingsService>();
                    services.AddSingleton<IThemeSelectorService, ThemeSelectorService>();
                    services.AddSingleton<IMaterialSelectorService, MaterialSelectorService>();
                    services.AddSingleton<IColorExtractionService, ColorExtractionService>();
                    services.AddSingleton<IDynamicBackgroundService, DynamicBackgroundService>();
                    services.AddSingleton<IActivationService, ActivationService>();

                    // Online Services
                    services.AddSingleton<CloudMusicApiService>();
                    services.AddSingleton<AggregatorClient>();
                    services.AddSingleton<SourceSlotService>();
                    services.AddSingleton<RecentPlayService>();

                    // Views and ViewModels
                    services.AddTransient<MainViewModel>();
                    services.AddTransient<RootPlayBarViewModel>();
                    services.AddSingleton<ShellViewModel>();
                    services.AddTransient<SettingsViewModel>();
                    services.AddTransient<SourceSettingsViewModel>();
                    services.AddTransient<HomeViewModel>();
                    services.AddTransient<RecentPlayViewModel>();
                    services.AddTransient<SearchViewModel>();
                    services.AddTransient<MusicLibraryViewModel>();
                    services.AddTransient<PlayQueueViewModel>();
                    services.AddSingleton<PlayListsViewModel>();
                    services.AddTransient<LyricViewModel>();
                    services.AddTransient<LocalSongsViewModel>();
                    services.AddSingleton<LocalAlbumsViewModel>();
                    services.AddSingleton<LocalArtistsViewModel>();
                    services.AddTransient<LocalAlbumDetailViewModel>();
                    services.AddTransient<LocalArtistDetailViewModel>();
                    services.AddTransient<PlayListDetailViewModel>();
                    services.AddTransient<OnlineSongsViewModel>();
                    services.AddTransient<OnlineAlbumsViewModel>();
                    services.AddTransient<OnlineArtistsViewModel>();
                    services.AddTransient<OnlinePlayListsViewModel>();
                    services.AddSingleton<OnlineAlbumDetailViewModel>();
                    services.AddSingleton<OnlineArtistDetailViewModel>();
                    services.AddSingleton<OnlinePlayListDetailViewModel>();
            

                    // Configuration
                    services
                        .AddOptions<LocalSettingsOptions>()
                        .Configure<IConfiguration>(
                            (settings, configuration) =>
                            {
                                var section = configuration.GetSection(
                                    nameof(LocalSettingsOptions)
                                );
                                // 手动绑定其他属性
                            }
                        );
                }
            )
            .Build(); //生成容器

        GetService<IAppNotificationService>().Initialize();
        UnhandledException += App_UnhandledException;
    }

    protected async override void OnLaunched(LaunchActivatedEventArgs args)
    {
        base.OnLaunched(args);
        await GetService<IActivationService>().ActivateAsync(args);
    }

    private void App_UnhandledException(
        object sender,
        Microsoft.UI.Xaml.UnhandledExceptionEventArgs e
    )
    {
        var exception = e.Exception;
        var errorMessage = $"未处理的异常: {exception.Message}";

        // 记录详细的异常信息到日志
        _logger.UnexpectedException(errorMessage, exception);

        // 记录堆栈跟踪和内部异常
        _logger.ZLogInformation(
            exception,
            $"异常详细信息: {exception.GetType().Name}, 堆栈跟踪: {exception.StackTrace}"
        );
        if (exception.InnerException is not null)
        {
            _logger.ZLogInformation(
                exception.InnerException,
                $"内部异常: {exception.InnerException.Message}"
            );
        }
        e.Handled = true;
    }
}

