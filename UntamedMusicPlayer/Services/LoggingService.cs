using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using UntamedMusicPlayer.Helpers;
using UntamedMusicPlayer.Messages;
using Windows.Storage;
using ZLogger;

namespace UntamedMusicPlayer.Services;

/// <summary>
/// 高性能日志服务
/// </summary>
public static class LoggingService
{
    private static ILoggerFactory? _loggerFactory;
    private static readonly Lock _lock = new();

    /// <summary>
    /// 日志工厂实例
    /// </summary>
    public static ILoggerFactory LoggerFactory
    {
        get
        {
            if (_loggerFactory is null)
            {
                lock (_lock)
                {
                    _loggerFactory ??= CreateLoggerFactory();
                }
            }
            return _loggerFactory;
        }
    }

    /// <summary>
    /// 初始化日志服务
    /// </summary>
    public static void Initialize()
    {
        _ = LoggerFactory; // 触发日志工厂创建
        _ = Task.Run(CleanupOldLogFiles); // 启动定期清理任务
    }

    /// <summary>
    /// 创建日志记录器
    /// </summary>
    public static ILogger<T> CreateLogger<T>() => LoggerFactory.CreateLogger<T>();

    /// <summary>
    /// 创建日志记录器
    /// </summary>
    public static ILogger CreateLogger(string categoryName) =>
        LoggerFactory.CreateLogger(categoryName);

    /// <summary>
    /// 关闭日志服务
    /// </summary>
    public static void Shutdown() => _loggerFactory?.Dispose();

    /// <summary>
    /// 创建日志工厂
    /// </summary>
    private static ILoggerFactory CreateLoggerFactory()
    {
        var logFolder = GetLogFolderPath();

        // 确保日志文件夹存在
        Directory.CreateDirectory(logFolder);

        // 创建日志工厂
        var loggerFactory = Microsoft.Extensions.Logging.LoggerFactory.Create(builder =>
        {
            builder.ClearProviders();

#if DEBUG
            builder.SetMinimumLevel(LogLevel.Debug);
#else
            builder.SetMinimumLevel(LogLevel.Information);
#endif

            // 添加文件日志提供程序
            var logFilePath = Path.Combine(logFolder, $"app-{DateTime.Now:yyyyMMdd}.log");
            // ZLogger 的文件写入是缓冲的, 进程一退缓冲就丢, 崩了等于没日志;
            // 这里换成逐条落盘的轻量写入, 代价可以忽略, 换来"出事必有记录"
            builder.AddProvider(new ImmediateFileLoggerProvider(logFilePath));

            // 添加Messenger日志提供程序（用于InfoBar显示）
            builder.AddProvider(new MessengerLoggerProvider());
        });

        return loggerFactory;
    }

    /// <summary>
    /// 获取日志文件夹路径
    /// </summary>
    public static string GetLogFolderPath()
    {
        // 打包与直跑 exe 两种情况都要能落地
        return Path.Combine(AppStorage.RootPath, "Logs");
    }

    /// <summary>
    /// 清理7天前的日志文件
    /// </summary>
    private static void CleanupOldLogFiles()
    {
        try
        {
            var logFolder = GetLogFolderPath();
            if (!Directory.Exists(logFolder))
            {
                return;
            }

            var cutoffDate = DateTime.Now.AddDays(-7);
            var logFiles = Directory.GetFiles(logFolder, "app-*.log");

            foreach (var file in logFiles)
            {
                var fileInfo = new FileInfo(file);
                if (fileInfo.CreationTime < cutoffDate)
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch { } // 忽略删除失败的文件
                }
            }
        }
        catch { } // 忽略清理过程中的异常
    }
}

/// <summary>
/// 逐条落盘的文件日志: 每次写完立刻 flush, 进程异常退出也不会丢最后几条
/// </summary>
internal sealed class ImmediateFileLoggerProvider : ILoggerProvider
{
    private readonly Lock _lock = new();
    private readonly string _path;
    private StreamWriter? _writer;

    public ImmediateFileLoggerProvider(string path)
    {
        _path = path;
        try
        {
            _writer = new StreamWriter(
                new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
                System.Text.Encoding.UTF8
            )
            {
                AutoFlush = true,
            };
            _writer.WriteLine(
                $"===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} 启动 (pid {Environment.ProcessId}) ====="
            );
        }
        catch
        {
            _writer = null; // 日志写不了也不能影响启动
        }
    }

    public ILogger CreateLogger(string categoryName) => new ImmediateFileLogger(this, categoryName);

    internal void Write(string category, LogLevel level, string message, Exception? exception)
    {
        if (_writer is null)
        {
            return;
        }
        var line =
            $"{DateTime.Now:HH:mm:ss.fff} [{level}] {category}: {message}"
            + (exception is not null ? Environment.NewLine + exception : "");
        lock (_lock)
        {
            try
            {
                _writer.WriteLine(line);
            }
            catch
            {
                // 写盘失败就放弃这一条, 不往上抛
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            try
            {
                _writer?.Dispose();
            }
            catch { }
            _writer = null;
        }
    }
}

internal sealed class ImmediateFileLogger(ImmediateFileLoggerProvider provider, string category)
    : ILogger
{
    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter
    )
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }
        var message = formatter is not null ? formatter(state, exception) : state?.ToString();
        provider.Write(category, logLevel, message ?? "", exception);
    }
}

/// <summary>
/// Messenger日志提供程序
/// </summary>
internal partial class MessengerLoggerProvider : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new MessengerLogger();

    public void Dispose() { }
}

/// <summary>
/// Messenger日志记录器
/// </summary>
internal class MessengerLogger() : ILogger
{
    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter
    )
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        var message = formatter(state, exception);
        if (!string.IsNullOrEmpty(message) || exception is not null)
        {
            var fullMessage = exception is not null ? $"{message} {exception.Message}" : message;
            StrongReferenceMessenger.Default.Send(new LogMessage(logLevel, fullMessage));
        }
    }
}
