using System.Text.Json;
using System.Text.Json.Nodes;
using System.ComponentModel;
using System.Runtime.InteropServices.WindowsRuntime;
using MemoryPack;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Media.Imaging;
using UntamedMusicPlayer.Contracts.Models;
using UntamedMusicPlayer.OnlineAPIs.Aggregator;
using UntamedMusicPlayer.Models;
using UntamedMusicPlayer.Services;
using Windows.Storage.Streams;
using ZLogger;

namespace UntamedMusicPlayer.OnlineAPIs.CloudMusicAPI;

[MemoryPackable]
public partial class BriefCloudOnlineSongInfo : IBriefOnlineSongInfo
{
    protected static readonly ILogger _logger =
        LoggingService.CreateLogger<BriefCloudOnlineSongInfo>();
    public bool IsPlayAvailable { get; set; } = false;
    public string Path { get; set; } = null!;
    public string Title { get; set; } = "";
    public long ID { get; set; } = 0;
    public virtual string Album { get; set; } = "";
    public long AlbumID { get; set; } = 0;
    public virtual string ArtistsStr { get; set; } = "";
    public long ArtistID { get; set; } = 0;
    public TimeSpan Duration { get; set; } = TimeSpan.Zero;
    public virtual string DurationStr { get; set; } = "";
    public string YearStr { get; set; } = "";
    public string GenreStr { get; set; } = "";

    /// <summary>
    /// 来源槽位. 0 为内置网易云, 1-5 为用户自定义的聚合音源.
    /// </summary>
    public byte SourceSlot { get; set; } = 0;

    /// <summary>
    /// 聚合音源里的原始 id
    /// </summary>
    public string AggregatorSongId { get; set; } = "";

    /// <summary>
    /// 聚合音源的封面地址
    /// </summary>
    public string AggregatorCoverUrl { get; set; } = "";

    [MemoryPackConstructor]
    public BriefCloudOnlineSongInfo() { }

    /// <summary>
    /// 从自定义聚合音源创建的构造函数
    /// </summary>
    public BriefCloudOnlineSongInfo(AggregatorSong song, byte sourceSlot)
    {
        SourceSlot = sourceSlot;
        AggregatorSongId = song.Id;
        AggregatorCoverUrl = song.CoverUrl;
        Title = song.Title;
        Album = string.IsNullOrWhiteSpace(song.Album) ? IBriefSongInfoBase._unknownAlbum : song.Album;
        ArtistsStr = string.IsNullOrWhiteSpace(song.Artist)
            ? IBriefSongInfoBase._unknownArtist
            : song.Artist;
        Duration = song.Duration;
        DurationStr = IBriefSongInfoBase.GetDurationStr(Duration);
        Path = song.Url;
        IsPlayAvailable = true;
        ID = ParseId(song.Id);
    }

    /// <summary>
    /// Create a durable playlist/favorites copy. Online stream URLs may be signed and expire;
    /// keep the provider identity and resolve a fresh URL when the user plays the saved item.
    /// </summary>
    public BriefCloudOnlineSongInfo CreatePersistentCopy() => new()
    {
        IsPlayAvailable = IsPlayAvailable,
        Path = string.Empty,
        Title = Title,
        ID = ID,
        Album = Album,
        AlbumID = AlbumID,
        ArtistsStr = ArtistsStr,
        ArtistID = ArtistID,
        Duration = Duration,
        DurationStr = DurationStr,
        YearStr = YearStr,
        GenreStr = GenreStr,
        SourceSlot = SourceSlot,
        AggregatorSongId = AggregatorSongId,
        // Only the opaque Subsonic cover-art id is durable. Never retain the signed URL.
        AggregatorCoverUrl = GetPersistentCoverReference(),
    };

    private string GetPersistentCoverReference()
    {
        const string prefix = "subsonic-cover:";
        if (SourceSlot == 0 || !AggregatorSongId.StartsWith("subsonic|", StringComparison.Ordinal)) return string.Empty;
        if (AggregatorCoverUrl.StartsWith(prefix, StringComparison.Ordinal))
            return IsSafeOpaqueCoverId(AggregatorCoverUrl[prefix.Length..]) ? AggregatorCoverUrl : string.Empty;
        if (!Uri.TryCreate(AggregatorCoverUrl, UriKind.Absolute, out var uri)
            || !uri.AbsolutePath.EndsWith("/rest/getCoverArt.view", StringComparison.OrdinalIgnoreCase)) return string.Empty;
        foreach (var part in uri.Query.TrimStart('?').Split('&'))
        {
            var pair = part.Split('=', 2);
            if (pair.Length == 2 && pair[0] == "id")
            {
                var coverId = Uri.UnescapeDataString(pair[1]);
                return IsSafeOpaqueCoverId(coverId) ? prefix + coverId : string.Empty;
            }
        }
        return string.Empty;
    }

    private static bool IsSafeOpaqueCoverId(string value) =>
        value.Length is > 0 and <= 512
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '~' or ':' or '-');

    /// <summary>
    /// 聚合音源的 id 多为字符串, 这里转成稳定的长整数用于去重
    /// </summary>
    public static long ParseId(string? rawId)
    {
        if (long.TryParse(rawId, out var parsed))
        {
            return parsed;
        }
        if (string.IsNullOrEmpty(rawId))
        {
            return 0;
        }
        var hash = 0L;
        foreach (var ch in rawId)
        {
            hash = (hash * 131) + ch;
        }
        return hash;
    }

    public BriefCloudOnlineSongInfo(JsonElement jInfo, bool isAvailable)
    {
        IsPlayAvailable = isAvailable;
        if (!isAvailable)
        {
            return;
        }
        try
        {
            ID = jInfo.GetProperty("id").GetInt64();
            var albumElement = jInfo.GetProperty("album");
            Title = jInfo.GetProperty("name").GetString()!;
            var album = albumElement.GetProperty("name").GetString()!;
            Album = string.IsNullOrWhiteSpace(album) ? IBriefSongInfoBase._unknownAlbum : album;
            AlbumID = albumElement.GetProperty("id").GetInt64();
            var artistsElement = jInfo.GetProperty("artists");
            if (artistsElement.GetArrayLength() > 0)
            {
                ArtistID = artistsElement[0].GetProperty("id").GetInt64();
            }
            string[] artists =
            [
                .. artistsElement
                    .EnumerateArray()
                    .Select(t => t.GetProperty("name").GetString()!)
                    .Distinct()
                    .DefaultIfEmpty(IBriefSongInfoBase._unknownArtist),
            ];
            ArtistsStr = IBriefSongInfoBase.GetArtistsStr(artists);
            Duration = TimeSpan.FromMilliseconds(jInfo.GetProperty("duration").GetInt64());
            DurationStr = IBriefSongInfoBase.GetDurationStr(Duration);
            YearStr = IBriefSongInfoBase.GetYearStr(
                (ushort)
                    DateTimeOffset
                        .FromUnixTimeMilliseconds(
                            albumElement.GetProperty("publishTime").GetInt64()
                        )
                        .Year
            );
        }
        catch
        {
            IsPlayAvailable = false;
        }
    }

    /// <summary>
    /// 从OnlineAlbumInfo创建的构造函数
    /// </summary>
    /// <param name="jInfo"></param>
    /// <param name="isAvailable"></param>
    /// <param name="year"></param>
    /// <param name="duration"></param>
    public BriefCloudOnlineSongInfo(JsonElement jInfo, ushort year)
    {
        try
        {
            ID = jInfo.GetProperty("id").GetInt64();
            Title = jInfo.GetProperty("name").GetString()!;
            var albumElement = jInfo.GetProperty("al");
            var album = albumElement.GetProperty("name").GetString()!;
            Album = string.IsNullOrWhiteSpace(album) ? IBriefSongInfoBase._unknownAlbum : album;
            AlbumID = albumElement.GetProperty("id").GetInt64();
            var artistsElement = jInfo.GetProperty("ar");
            if (artistsElement.GetArrayLength() > 0)
            {
                ArtistID = artistsElement[0].GetProperty("id").GetInt64();
            }
            string[] artists =
            [
                .. artistsElement
                    .EnumerateArray()
                    .Select(t => t.GetProperty("name").GetString()!)
                    .Distinct()
                    .DefaultIfEmpty(IBriefSongInfoBase._unknownArtist),
            ];
            ArtistsStr = IBriefSongInfoBase.GetArtistsStr(artists);
            Duration = TimeSpan.FromMilliseconds(jInfo.GetProperty("dt").GetInt64());
            DurationStr = IBriefSongInfoBase.GetDurationStr(Duration);
            YearStr = IBriefSongInfoBase.GetYearStr(year);
            IsPlayAvailable = true;
        }
        catch
        {
            IsPlayAvailable = false;
        }
    }

    public BriefCloudOnlineSongInfo(JsonNode jInfo)
    {
        try
        {
            ID = (long)jInfo["id"]!;
            Title = (string)jInfo["name"]!;
            Album = (string)jInfo["al"]!["name"]!;
            AlbumID = (long)jInfo["al"]!["id"]!;
            ArtistID = (long)jInfo["ar"]![0]!["id"]!;
            ArtistsStr = IBriefSongInfoBase.GetArtistsStr([
                .. jInfo["ar"]!
                    .AsArray()
                    .Select(t => (string)t!["name"]!)
                    .Distinct()
                    .DefaultIfEmpty(IBriefSongInfoBase._unknownArtist),
            ]);
            Duration = TimeSpan.FromMilliseconds((long)jInfo["dt"]!);
            DurationStr = IBriefSongInfoBase.GetDurationStr(Duration);
            YearStr = IBriefSongInfoBase.GetYearStr(
                (ushort)DateTimeOffset.FromUnixTimeMilliseconds((long)jInfo["publishTime"]!).Year
            );
            IsPlayAvailable = true;
        }
        catch (Exception ex)
        {
            IsPlayAvailable = false;
            _logger.ZLogInformation(ex, $"读取网易云音乐歌曲信息时发生错误");
        }
    }
}

public sealed class DetailedCloudOnlineSongInfo : BriefCloudOnlineSongInfo, IDetailedOnlineSongInfo, INotifyPropertyChanged
{
    public bool IsOnline { get; set; } = true;
    public string AlbumArtistsStr { get; set; } = "";
    public string ArtistAndAlbumStr { get; set; } = "";
    private BitmapImage? _cover;
    public BitmapImage? Cover
    {
        get => _cover;
        set
        {
            if (ReferenceEquals(_cover, value)) return;
            _cover = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Cover)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Successfully downloaded cover bytes used by the UI and SMTC for this song.</summary>
    public byte[]? CoverBuffer { get; set; }
    public string? CoverPath { get; set; }
    public string ItemType { get; set; } = "";
    public string BitRate { get; set; } = "";
    public string TrackStr { get; set; } = "";
    public string Lyric { get; set; } = "";

    public DetailedCloudOnlineSongInfo() { }

    public static async Task<DetailedCloudOnlineSongInfo> CreateAsync(BriefCloudOnlineSongInfo info)
    {
        // A completed cache entry is already a playable source. Do not require the
        // provider (or artwork server) to be reachable before offline playback.
        if (OnlinePlaybackCache.TryGetCachedPath(info, AudioQualityService.Level, out var cachedPath))
        {
            var cachedSong = new DetailedCloudOnlineSongInfo
            {
                SourceSlot = info.SourceSlot,
                AggregatorSongId = info.AggregatorSongId,
                AggregatorCoverUrl = info.AggregatorCoverUrl,
                ID = info.ID,
                Title = info.Title,
                Album = info.Album,
                AlbumID = info.AlbumID,
                ArtistID = info.ArtistID,
                ArtistsStr = info.ArtistsStr,
                AlbumArtistsStr = info.ArtistsStr,
                ArtistAndAlbumStr = IDetailedSongInfoBase.GetArtistAndAlbumStr(info.Album, info.ArtistsStr),
                Duration = info.Duration,
                DurationStr = info.DurationStr,
                YearStr = info.YearStr,
                GenreStr = info.GenreStr,
                Path = cachedPath,
                ItemType = System.IO.Path.GetExtension(cachedPath),
                IsPlayAvailable = true,
                IsOnline = true,
            };
            // Audio remains playable offline. Restore artwork from its independent
            // stable-ID cache first; if that entry is missing, fetch it in the background
            // so a song cached before its cover arrived does not keep the placeholder forever.
            try
            {
                cachedSong.CoverPath = await ResolveAggregatorCoverUrlAsync(info).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.ZLogDebug(ex, $"解析在线封面地址失败: {info.Title}");
            }
            await LoadCoverAsync(cachedSong, allowNetwork: false);
            if (cachedSong.Cover is null && !string.IsNullOrWhiteSpace(cachedSong.CoverPath))
            {
                _ = LoadCoverInBackgroundAsync(cachedSong);
            }
            return cachedSong;
        }
        if (info.SourceSlot != 0)
        {
            return await CreateFromAggregatorAsync(info);
        }
        var detailedInfo = new DetailedCloudOnlineSongInfo
        {
            IsPlayAvailable = info.IsPlayAvailable,
            ID = info.ID,
            Title = info.Title,
            AlbumID = info.AlbumID,
            ArtistID = info.ArtistID,
            DurationStr = info.DurationStr,
        };
        var api = App.GetService<CloudMusicApiService>();
        var songUrlTask = api.RequestAsync(
            CloudMusicApiProviders.SongUrl,
            new Dictionary<string, string> { { "id", $"{info.ID}" } }
        );
        var albumTask = api.RequestAsync(
            CloudMusicApiProviders.Album,
            new Dictionary<string, string> { { "id", $"{info.AlbumID}" } }
        );
        var lyricTask = api.RequestAsync(
            CloudMusicApiProviders.Lyric,
            new Dictionary<string, string> { { "id", $"{info.ID}" } }
        );
        await Task.WhenAll(songUrlTask, albumTask, lyricTask);
        var (_, songUrlResult) = songUrlTask.Result;
        var (_, albumResult) = albumTask.Result;
        var (_, lyricResult) = lyricTask.Result;
        try
        {
            detailedInfo.Path = (string)songUrlResult["data"]![0]!["url"]!; // 临时链接可能过期, 所以重新获取
            if (info.Album != IBriefSongInfoBase._unknownAlbum)
            {
                detailedInfo.Album = info.Album;
                detailedInfo.CoverPath = (string)albumResult["album"]!["picUrl"]!;
                if (!string.IsNullOrEmpty(detailedInfo.CoverPath))
                {
                    _ = LoadCoverInBackgroundAsync(detailedInfo);
                }
                string[] albumArtists =
                [
                    .. ((JsonArray)albumResult["album"]!["artists"]!)
                        .Select(t => (string)t!["name"]!)
                        .Distinct(),
                ];
                detailedInfo.AlbumArtistsStr = IDetailedSongInfoBase.GetAlbumArtistsStr(
                    albumArtists
                );
                detailedInfo.YearStr = IBriefSongInfoBase.GetYearStr(
                    (ushort)
                        DateTimeOffset
                            .FromUnixTimeMilliseconds((long)albumResult["album"]!["publishTime"]!)
                            .Year
                );
            }
            detailedInfo.ArtistsStr =
                info.ArtistsStr == IBriefSongInfoBase._unknownArtist ? "" : info.ArtistsStr;
            detailedInfo.ArtistAndAlbumStr = IDetailedSongInfoBase.GetArtistAndAlbumStr(
                detailedInfo.Album,
                detailedInfo.ArtistsStr
            );
            detailedInfo.ItemType = $".{(string)songUrlResult["data"]![0]!["type"]!}";
            detailedInfo.BitRate = $"{((int)songUrlResult["data"]![0]!["br"]!) / 1000} kbps";
            detailedInfo.Lyric = (string)lyricResult["lrc"]!["lyric"]!;
            return detailedInfo;
        }
        catch (NullReferenceException)
        {
            if (string.IsNullOrWhiteSpace(detailedInfo.Path))
            {
                detailedInfo.IsPlayAvailable = false;
            }
            return detailedInfo;
        }
        catch (Exception ex)
        {
            detailedInfo.IsPlayAvailable = false;
            _logger.ZLogInformation(ex, $"读取网易云音乐{info.ID}详细信息时发生错误");
            return detailedInfo;
        }
    }

    private static async Task<DetailedCloudOnlineSongInfo> CreateFromAggregatorAsync(
        BriefCloudOnlineSongInfo info
    )
    {
        var detailedInfo = new DetailedCloudOnlineSongInfo
        {
            SourceSlot = info.SourceSlot,
            AggregatorSongId = info.AggregatorSongId,
            AggregatorCoverUrl = info.AggregatorCoverUrl,
            ID = info.ID,
            Title = info.Title,
            Album = info.Album,
            ArtistsStr =
                info.ArtistsStr == IBriefSongInfoBase._unknownArtist ? "" : info.ArtistsStr,
            Duration = info.Duration,
            DurationStr = info.DurationStr,
            AlbumArtistsStr = info.ArtistsStr,
            ArtistAndAlbumStr = IDetailedSongInfoBase.GetArtistAndAlbumStr(
                info.Album,
                info.ArtistsStr
            ),
            IsOnline = true,
        };
        try
        {
            var slots = App.GetService<SourceSlotService>();
            await slots.EnsureLoadedAsync();
            var config = slots.Get(info.SourceSlot);
            var client = App.GetService<AggregatorClient>();
            var coverUrl = await ResolveAggregatorCoverUrlAsync(info).ConfigureAwait(false);
            detailedInfo.AggregatorCoverUrl = coverUrl;
            // A playlist stores the stable provider identity alongside display metadata. The
            // URL in Path is a short-lived playback link and may have expired since the song
            // was favorited, so always resolve a fresh URL when materializing an online song.
            var url = await client.GetPlayUrlAsync(
                config.BaseUrl,
                config.Cookie,
                info.AggregatorSongId,
                info.Title,
                info.ArtistsStr,
                info.Album,
                coverUrl,
                config.UserName,
                config.Token
            );
            if (string.IsNullOrWhiteSpace(url))
            {
                detailedInfo.IsPlayAvailable = false;
                return detailedInfo;
            }
            detailedInfo.Path = url;
            // 拿到直链才算能播; 这一句漏了会让所有自定义音源的歌被判成"不可播放"而静默停下
            detailedInfo.IsPlayAvailable = true;
            var extension = System.IO.Path.GetExtension(url.Split('?')[0]);
            detailedInfo.ItemType = string.IsNullOrWhiteSpace(extension) ? "" : extension;
            if (!string.IsNullOrWhiteSpace(coverUrl))
            {
                detailedInfo.CoverPath = coverUrl;
                // Artwork is optional. Do not hold audio source creation on a slow cover host.
                _ = LoadCoverInBackgroundAsync(detailedInfo);
            }
            detailedInfo.Lyric = "";
            return detailedInfo;
        }
        catch (Exception ex)
        {
            detailedInfo.IsPlayAvailable = false;
            _logger.ZLogInformation(ex, $"读取自定义音源歌曲{info.Title}详细信息时发生错误");
            return detailedInfo;
        }
    }

    /// <summary>
    /// Resolve the durable cover reference into a fetchable URL. Subsonic cover ids are
    /// stored without credentials ("subsonic-cover:...") and need the source slot to sign the request.
    /// </summary>
    private static async Task<string> ResolveAggregatorCoverUrlAsync(BriefCloudOnlineSongInfo info)
    {
        var raw = info.AggregatorCoverUrl;
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        const string coverPrefix = "subsonic-cover:";
        if (!raw.StartsWith(coverPrefix, StringComparison.Ordinal)) return raw;
        var slots = App.GetService<SourceSlotService>();
        await slots.EnsureLoadedAsync();
        var config = slots.Get(info.SourceSlot);
        return AggregatorClient.GetSubsonicCoverUrl(
            config.BaseUrl,
            config.UserName,
            config.Token,
            raw[coverPrefix.Length..]
        );
    }

    private static async Task LoadCoverInBackgroundAsync(DetailedCloudOnlineSongInfo info)
    {
        if (!await LoadCoverAsync(info).ConfigureAwait(false)) return;
        App.MainWindow?.DispatcherQueue.TryEnqueue(() => Data.MusicPlayer.RefreshCoverIfCurrent(info));
    }

    private static async Task<bool> LoadCoverAsync(
        DetailedCloudOnlineSongInfo info,
        bool allowNetwork = true
    )
    {
        try
        {
            var cachedBytes = await OnlineCoverCache.TryGetAsync(info).ConfigureAwait(false);
            _logger.ZLogDebug($"封面缓存读取: {info.Title}, hit={cachedBytes is not null}");
            if (cachedBytes is not null)
            {
                if (await DecodeAndSetCoverAsync(info, cachedBytes).ConfigureAwait(false)) return true;
                // 缓存解码失败属于坏条目: 摘除后允许下次重新从网络拉取
                OnlineCoverCache.Invalidate(info);
            }

            if (!allowNetwork)
            {
                _logger.ZLogDebug($"封面缓存缺失且离线: {info.Title}");
                return false;
            }

            var bytes = await OnlineCoverImageLoader.LoadBytesAsync(info.CoverPath).ConfigureAwait(false);
            if (bytes is null || bytes.Length == 0)
            {
                return false;
            }

            if (!await DecodeAndSetCoverAsync(info, bytes).ConfigureAwait(false)) return false;
            // 只有解码成功的结果才落盘; 网络失败不写缓存, 下次访问自然重试
            await OnlineCoverCache.StoreAsync(info, bytes).ConfigureAwait(false);
            _logger.ZLogDebug($"封面缓存写入: {info.Title}, bytes={bytes.Length}");
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> DecodeAndSetCoverAsync(
        DetailedCloudOnlineSongInfo info,
        byte[] bytes
    )
    {
        try
        {
            var dispatcher = App.MainWindow?.DispatcherQueue;
            if (dispatcher is null) return false;
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!dispatcher.TryEnqueue(async () =>
            {
                try
                {
                    using var imageStream = new InMemoryRandomAccessStream();
                    await imageStream.WriteAsync(bytes.AsBuffer());
                    imageStream.Seek(0);
                    var bitmap = new BitmapImage();
                    await bitmap.SetSourceAsync(imageStream);
                    if (bitmap.PixelWidth == 0 || bitmap.PixelHeight == 0)
                    {
                        tcs.TrySetResult(false);
                        return;
                    }
                    info.CoverBuffer = bytes;
                    info.Cover = bitmap;
                    tcs.TrySetResult(true);
                }
                catch
                {
                    tcs.TrySetResult(false);
                }
            })) return false;
            return await tcs.Task;
        }
        catch
        {
            return false;
        }
    }
}
