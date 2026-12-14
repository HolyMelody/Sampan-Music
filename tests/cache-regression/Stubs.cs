using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
namespace UntamedMusicPlayer.Contracts.Models
{
    public interface IBriefSongInfoBase
    {
        public const string _unknownAlbum = "unknown album", _unknownArtist = "unknown artist";
        string Title { get; } string Path { get; }
        public static string GetArtistsStr(string[] values) => string.Join(", ", values);
        public static string GetDurationStr(TimeSpan value) => value.ToString();
        public static string GetYearStr(ushort value) => value.ToString();
    }
    public interface IBriefOnlineSongInfo : IBriefSongInfoBase { byte SourceSlot { get; } long ID { get; } }
}
namespace UntamedMusicPlayer.OnlineAPIs.Aggregator
{
    public sealed class AggregatorSong { public string Id { get; set; } = ""; public string Title { get; set; } = ""; public string Album { get; set; } = ""; public string Artist { get; set; } = ""; public string CoverUrl { get; set; } = ""; public string Url { get; set; } = ""; public TimeSpan Duration { get; set; } }
}
namespace Microsoft.UI.Xaml.Media.Imaging { public sealed class BitmapImage { } }
namespace UntamedMusicPlayer.Services { public static class LoggingService { public static ILogger CreateLogger(string name) => NullLogger.Instance; public static ILogger CreateLogger<T>() => NullLogger.Instance; } }
namespace ZLogger
{
    public static class Extensions
    {
        public static void ZLogInformation(this ILogger logger, string text) { }
        public static void ZLogInformation(this ILogger logger, Exception ex, string text) { }
        public static void ZLogDebug(this ILogger logger, string text) { }
        public static void ZLogDebug(this ILogger logger, Exception ex, string text) { }
    }
}
