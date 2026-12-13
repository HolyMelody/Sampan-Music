using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using UntamedMusicPlayer.Contracts.Models;
using UntamedMusicPlayer.Models;
using UntamedMusicPlayer.Views;

namespace UntamedMusicPlayer.ViewModels;

public sealed class OnlineSongsViewModel
{
    // 列表项是单击即播；用户习惯双击，第二下会再播一次同一首，表现为"闪一下"
    private object? _lastClicked;
    private DateTime _lastClickTime;

    public OnlineSongsViewModel() { }

    public void OnlineSongsSongListView_ItemClick(object _, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not IBriefOnlineSongInfo info)
        {
            return;
        }
        if (
            ReferenceEquals(info, _lastClicked)
            && (DateTime.UtcNow - _lastClickTime).TotalMilliseconds < 500
        )
        {
            return;
        }
        _lastClicked = info;
        _lastClickTime = DateTime.UtcNow;
        Data.PlayQueueManager.SetNormalPlayQueue(
            $"OnlineSongs:{Data.OnlineMusicLibrary.SearchKeyWords}",
            Data.OnlineMusicLibrary.OnlineSongInfoList
        );
        Data.MusicPlayer.PlaySongByInfo(info);
    }

    public void OnlineSongsPlayButton_Click(IBriefOnlineSongInfo info)
    {
        Data.PlayQueueManager.SetNormalPlayQueue(
            $"OnlineSongs:{Data.OnlineMusicLibrary.SearchKeyWords}",
            Data.OnlineMusicLibrary.OnlineSongInfoList
        );
        Data.MusicPlayer.PlaySongByInfo(info);
    }

    public void OnlineSongsPlayNextButton_Click(IBriefOnlineSongInfo info)
    {
        if (Data.PlayQueueManager.CurrentQueue.Count == 0)
        {
            var list = new List<IBriefOnlineSongInfo> { info };
            Data.PlayQueueManager.SetNormalPlayQueue("OnlineSongs:Part", list);
            Data.MusicPlayer.PlaySongByInfo(info);
        }
        else
        {
            Data.PlayQueueManager.AddSongsToNextPlay([info]);
        }
    }

    public void AddToPlayQueueButton_Click(IBriefOnlineSongInfo info)
    {
        if (Data.PlayQueueManager.CurrentQueue.Count == 0)
        {
            var list = new List<IBriefOnlineSongInfo> { info };
            Data.PlayQueueManager.SetNormalPlayQueue("OnlineSongs:Part", list);
            Data.MusicPlayer.PlaySongByInfo(info);
        }
        else
        {
            Data.PlayQueueManager.AddSongsToEnd([info]);
        }
    }

    public async void AddToPlaylistButton_Click(IBriefOnlineSongInfo info, PlaylistInfo playlist)
    {
        await Data.PlaylistLibrary.AddToPlaylist(playlist, info);
    }

    public async void ShowAlbumButton_Click(IBriefOnlineSongInfo info)
    {
        // 自定义音源没有专辑详情页, 走网易云那套只会空引用
        if (info.SourceSlot != 0)
        {
            return;
        }
        try
        {
            var onlineAlbumInfo = await IBriefOnlineAlbumInfo.CreateFromSongInfoAsync(info);
            if (onlineAlbumInfo is not null)
            {
                Data.SelectedOnlineAlbum = onlineAlbumInfo;
                Data.ShellPage!.Navigate(
                    nameof(OnlineAlbumDetailPage),
                    "",
                    new SuppressNavigationTransitionInfo()
                );
            }
        }
        catch (Exception)
        {
            // 拿不到专辑资料就留在这一页
        }
    }

    public async void ShowArtistButton_Click(IBriefOnlineSongInfo info)
    {
        // 同上: 只有内置音源才有歌手详情
        if (info.SourceSlot != 0)
        {
            return;
        }
        try
        {
            var onlineArtistInfo = await IBriefOnlineArtistInfo.CreateFromSongInfoAsync(info);
            if (onlineArtistInfo is not null)
            {
                Data.SelectedOnlineArtist = onlineArtistInfo;
                Data.ShellPage!.Navigate(
                    nameof(OnlineArtistDetailPage),
                    "",
                    new SuppressNavigationTransitionInfo()
                );
            }
        }
        catch (Exception)
        {
            // 歌手资料拿不到就安静地留在这页, 不要弹未处理异常
        }
    }
}
