using System.Globalization;
using System.Text;
using UntamedMusicPlayer.Helpers;

namespace UntamedMusicPlayer.Services;

/// <summary>
/// Small, independent lifecycle journal. A leftover session indicates an unfinished
/// process lifetime; it does not identify why that process ended.
/// </summary>
internal static class CrashDiagnostics
{
    private static readonly object Gate = new();
    private static readonly string SessionId = Guid.NewGuid().ToString("N");
    private static FileStream? _sessionMarker;
    private static string? _markerPath;
    private static int _initialized;
    private static int _expectedExit;
    private static int _fatalException;

    internal static void Initialize()
    {
        if (Interlocked.Exchange(ref _initialized, 1) != 0) return;

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.IsTerminating) Volatile.Write(ref _fatalException, 1);
            RecordException("appdomain-unhandled", args.ExceptionObject as Exception);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
            RecordException("task-unobserved", args.Exception);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => OnProcessExit();

        try
        {
            var folder = Path.Combine(AppStorage.RootPath, "Logs");
            Directory.CreateDirectory(folder);
            foreach (var marker in Directory.EnumerateFiles(folder, "process-session-*.pending"))
            {
                try
                {
                    // An active process holds its marker open without write sharing.
                    // Do not report another concurrently running instance as a crash.
                    using (new FileStream(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                    Mark("previous-session-unfinished");
                    File.Delete(marker);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            _markerPath = Path.Combine(folder, $"process-session-{SessionId}.pending");
            _sessionMarker = new FileStream(_markerPath, FileMode.CreateNew,
                FileAccess.Write, FileShare.Read);
            _sessionMarker.Write(Encoding.UTF8.GetBytes($"{DateTimeOffset.UtcNow:O} pid={Environment.ProcessId}"));
            _sessionMarker.Flush(flushToDisk: true);
        }
        catch
        {
            // Diagnostics must never prevent startup, including a full or read-only disk.
        }
        Mark("process-start");
    }

    internal static void Mark(string fixedEventName)
    {
        if (fixedEventName is "exit-requested" or "window-closed")
            Volatile.Write(ref _expectedExit, 1);
        if (fixedEventName == "audio-cleanup-timeout")
            Volatile.Write(ref _fatalException, 1);
        Write(fixedEventName, null);
    }

    internal static void RecordException(string fixedEventName, Exception? exception) =>
        Write(fixedEventName, exception);

    private static void Write(string eventName, Exception? exception)
    {
        try
        {
            // Callers pass code constants only. Reject accidental free text so URLs,
            // credentials and exception messages cannot enter this journal.
            if (eventName.Length > 64 || eventName.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
                eventName = "diagnostic-event";
            var exceptionMetadata = exception is null ? "" :
                $" type={exception.GetType().FullName} hresult=0x{exception.HResult:X8}";
            var version = typeof(CrashDiagnostics).Assembly.GetName().Version;
            var now = DateTimeOffset.UtcNow;
            var line = FormattableString.Invariant(
                $"{now:O} event={eventName} session={SessionId} pid={Environment.ProcessId} version={version}{exceptionMetadata}\r\n");
            lock (Gate)
            {
                var folder = Path.Combine(AppStorage.RootPath, "Logs");
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, $"process-{now.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.log");
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                stream.Write(Encoding.UTF8.GetBytes(line));
                stream.Flush(flushToDisk: true);
            }
        }
        catch
        {
            // No logging dependency and no exception propagation on failure paths.
        }
    }

    private static void OnProcessExit()
    {
        Mark("process-exit");
        try
        {
            _sessionMarker?.Dispose();
            if (Volatile.Read(ref _expectedExit) != 0 && Volatile.Read(ref _fatalException) == 0
                && _markerPath is not null)
                File.Delete(_markerPath);
        }
        catch { }
    }
}
