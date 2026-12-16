using System.Collections.Concurrent;
using System.Text.Json;

// Compilation/platform seams only. LocalSettingsService and AI store are linked production files.
namespace Microsoft.Extensions.Options
{
    public interface IOptions<out T> { T Value { get; } }
    internal sealed record TestOptions<T>(T Value) : IOptions<T>;
}

namespace Microsoft.Extensions.Logging
{
    public interface ILogger { }
    internal sealed class TestLogger : ILogger { }
}

namespace UntamedMusicPlayer.Services
{
    public static class LoggingService
    {
        public static Microsoft.Extensions.Logging.ILogger CreateLogger<T>() => new Microsoft.Extensions.Logging.TestLogger();
    }
}

namespace ZLogger
{
    internal static class TestLogExtensions
    {
        internal static readonly ConcurrentQueue<Exception> Errors = new();
        public static void ZLogError(this Microsoft.Extensions.Logging.ILogger logger, Exception error, string message) => Errors.Enqueue(error);
        public static void ZLogWarning(this Microsoft.Extensions.Logging.ILogger logger, string message) { }
    }
}

namespace UntamedMusicPlayer.Helpers
{
    public static class RuntimeHelper
    {
        // Never enter the mocked WinRT storage branch.
        public static bool IsMSIX => false;
    }

    public static class Json
    {
        // Production's unrelated source-generation graph is replaced by ordinary STJ only.
        // Hooks schedule serialization deterministically; they do not replace file I/O.
        public static Func<object, Task>? BeforeSerialize { get; set; }
        public static Func<object, Task>? AfterSerialize { get; set; }

        public static Task<T?> ToObjectAsync<T>(string value) =>
            Task.FromResult(JsonSerializer.Deserialize<T>(value));

        public static async Task<string> StringifyAsync(object value)
        {
            if (BeforeSerialize is { } before) await before(value);
            var json = JsonSerializer.Serialize(value, value.GetType());
            if (AfterSerialize is { } after) await after(value);
            return json;
        }

        public static void ResetHooks() { BeforeSerialize = null; AfterSerialize = null; }
    }
}

namespace Windows.Storage
{
    // These exist for compilation only and throw if the supposedly unpackaged test enters WinRT.
    public sealed class ApplicationDataCompositeValue : Dictionary<string, object> { }
    public sealed class ApplicationDataContainer
    {
        public IDictionary<string, object> Values => throw new NotSupportedException("WinRT Composite is outside this harness.");
    }
    public sealed class ApplicationData
    {
        public static ApplicationData Current => throw new NotSupportedException("WinRT is outside this harness.");
        public ApplicationDataContainer LocalSettings => throw new NotSupportedException();
    }
}
