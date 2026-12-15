using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using UntamedMusicPlayer.Contracts.Models;
using UntamedMusicPlayer.Helpers;
using UntamedMusicPlayer.Models;
using UntamedMusicPlayer.Services;

namespace UntamedMusicPlayer.ViewModels;

public sealed class RecentPlayEntry : ObservableObject
{
    private bool _isCached;

    public IBriefSongInfoBase Song { get; }
    public Visibility CacheLabelVisibility => Song is IBriefOnlineSongInfo
        ? Visibility.Visible
        : Visibility.Collapsed;
    public double Opacity => IsCached ? 1.0 : 0.46;
    public string CacheStatusText => IsCached
        ? "RecentPlay_Cached".GetLocalized()
        : "RecentPlay_OnlineOnly".GetLocalized();

    public bool IsCached
    {
        get => _isCached;
        private set
        {
            if (SetProperty(ref _isCached, value))
            {
                OnPropertyChanged(nameof(Opacity));
                OnPropertyChanged(nameof(CacheStatusText));
            }
        }
    }

    public RecentPlayEntry(IBriefSongInfoBase song)
    {
        Song = song;
        RefreshCacheState();
    }

    public void RefreshCacheState()
    {
        IsCached = Song switch
        {
            IBriefOnlineSongInfo => OnlinePlaybackCache.HasCachedFile(Song, AudioQualityService.Level),
            BriefLocalSongInfo local => File.Exists(local.Path),
            BriefUnknownSongInfo unknown => !unknown.IsOnline
                && !string.IsNullOrWhiteSpace(unknown.Path)
                && File.Exists(unknown.Path),
            _ => false,
        };
    }
}

public sealed class RecentPlayViewModel : ObservableObject
{
    private readonly RecentPlayService _recentPlayService = App.GetService<RecentPlayService>();
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();
    private readonly DispatcherTimer _cacheRefreshTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    public ObservableCollection<RecentPlayEntry> Songs { get; } = [];
    public Visibility EmptyVisibility => Songs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ListVisibility => Songs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

    public RecentPlayViewModel()
    {
        _recentPlayService.Songs.CollectionChanged += RecentSongs_CollectionChanged;
        _cacheRefreshTimer.Tick += (_, _) => RefreshCacheStates();
    }

    public async Task LoadAsync()
    {
        await _recentPlayService.EnsureLoadedAsync();
        RefreshSongs();
        _cacheRefreshTimer.Start();
    }

    public void StopCacheRefresh() => _cacheRefreshTimer.Stop();

    public void Play(RecentPlayEntry entry)
    {
        try
        {
            var queue = Songs.Select(item => item.Song).Reverse().ToList();
            Data.PlayQueueManager.SetNormalPlayQueue("Recent:Page", queue);
            Data.MusicPlayer.PlaySongByInfo(entry.Song);
        }
        catch { }
    }

    private void RecentSongs_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_dispatcher.HasThreadAccess)
        {
            RefreshSongs();
            return;
        }
        _dispatcher.TryEnqueue(RefreshSongs);
    }

    private void RefreshSongs()
    {
        var source = _recentPlayService.Songs.ToArray();
        for (var i = 0; i < source.Length; i++)
        {
            if (i < Songs.Count && ReferenceEquals(Songs[i].Song, source[i]))
            {
                Songs[i].RefreshCacheState();
                continue;
            }

            var existingIndex = -1;
            for (var j = i + 1; j < Songs.Count; j++)
            {
                if (ReferenceEquals(Songs[j].Song, source[i]))
                {
                    existingIndex = j;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                Songs.Move(existingIndex, i);
                Songs[i].RefreshCacheState();
            }
            else
            {
                Songs.Insert(i, new RecentPlayEntry(source[i]));
            }
        }

        while (Songs.Count > source.Length)
        {
            Songs.RemoveAt(Songs.Count - 1);
        }
        OnPropertyChanged(nameof(EmptyVisibility));
        OnPropertyChanged(nameof(ListVisibility));
    }

    private void RefreshCacheStates()
    {
        foreach (var song in Songs)
        {
            song.RefreshCacheState();
        }
    }
}
