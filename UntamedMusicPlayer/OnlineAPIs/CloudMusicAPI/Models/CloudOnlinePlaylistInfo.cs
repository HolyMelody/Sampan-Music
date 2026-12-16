using System.Text.Json;
using Microsoft.UI.Xaml.Media.Imaging;
using UntamedMusicPlayer.Contracts.Models;
using UntamedMusicPlayer.OnlineAPIs.CloudMusicAPI.Helpers;
using UntamedMusicPlayer.Services;
using ZLinq;

namespace UntamedMusicPlayer.OnlineAPIs.CloudMusicAPI.Models;

public class BriefCloudOnlinePlaylistInfo : IBriefOnlinePlaylistInfo
{
    public long ID { get; set; }
    public string Name { get; set; } = null!;
    public string TotalSongNumStr { get; set; } = null!;
    public BitmapImage? Cover { get; set; }
    public string? CoverPath { get; set; }

    public static async Task<BriefCloudOnlinePlaylistInfo> CreateAsync(JsonElement jInfo)
    {
        var info = new BriefCloudOnlinePlaylistInfo();
        try
        {
            Task? coverTask = null;
            info.CoverPath = jInfo.GetProperty("coverImgUrl").GetString();
            if (!string.IsNullOrEmpty(info.CoverPath))
            {
                coverTask = LoadCoverAsync(info);
            }
            info.ID = jInfo.GetProperty("id").GetInt64();
            info.Name = jInfo.GetProperty("name").GetString()!;
            var totalSongNum = jInfo.GetProperty("trackCount").GetInt32();
            info.TotalSongNumStr = IBriefOnlinePlaylistInfo.GetTotalSongNumStr(totalSongNum);
            if (coverTask is not null)
            {
                await coverTask;
            }
        }
        catch { }
        return info;
    }

    private static async Task<bool> LoadCoverAsync(BriefCloudOnlinePlaylistInfo info)
    {
        var bitmap = await OnlineCoverImageLoader.LoadAsync(info.CoverPath).ConfigureAwait(false);
        if (bitmap is not null)
        {
            info.Cover = bitmap;
        }
        return bitmap is not null;
    }
}

public sealed class DetailedCloudOnlinePlaylistInfo
    : BriefCloudOnlinePlaylistInfo,
        IDetailedOnlinePlaylistInfo
{
    public string? Introduction { get; set; }
    public List<IBriefOnlineSongInfo> SongList { get; set; } = [];

    public static async Task<DetailedCloudOnlinePlaylistInfo> CreateAsync(
        BriefCloudOnlinePlaylistInfo briefInfo
    )
    {
        var info = new DetailedCloudOnlinePlaylistInfo
        {
            ID = briefInfo.ID,
            Name = briefInfo.Name,
            TotalSongNumStr = briefInfo.TotalSongNumStr,
            Cover = briefInfo.Cover,
            CoverPath = briefInfo.CoverPath,
        };
        try
        {
            var api = App.GetService<CloudMusicApiService>();
            var (_, result) = await api.RequestAsync(
                CloudMusicApiProviders.PlaylistDetail,
                new Dictionary<string, string> { { "id", $"{briefInfo.ID}" } }
            );
            using var document = JsonDocument.Parse(result.ToJsonString());
            var root = document.RootElement;
            var playlistElement = root.GetProperty("playlist");
            info.Introduction = playlistElement.GetProperty("description").GetString();
            var tracksElement = playlistElement.GetProperty("trackIds");
            var actualCount = tracksElement.GetArrayLength();
            if (actualCount == 0)
            {
                return info;
            }
            var trackIds = tracksElement
                .EnumerateArray()
                .AsValueEnumerable()
                .Select(t => t.GetProperty("id").GetInt64())
                .ToArray();
            info.SongList =
            [
                .. (await CloudSongSearchHelper.SearchSongsByIDsAsync(trackIds))
                    .AsValueEnumerable()
                    .Cast<IBriefOnlineSongInfo>(),
            ];
        }
        catch { }
        return info;
    }
}
