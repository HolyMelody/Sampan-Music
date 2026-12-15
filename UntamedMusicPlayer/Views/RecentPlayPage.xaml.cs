using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UntamedMusicPlayer.ViewModels;

namespace UntamedMusicPlayer.Views;

public sealed partial class RecentPlayPage : Page
{
    public RecentPlayViewModel ViewModel { get; }

    public RecentPlayPage()
    {
        ViewModel = App.GetService<RecentPlayViewModel>();
        InitializeComponent();
        Loaded += RecentPlayPage_Loaded;
        Unloaded += RecentPlayPage_Unloaded;
    }

    private async void RecentPlayPage_Loaded(object sender, RoutedEventArgs e) => await ViewModel.LoadAsync();

    private void RecentPlayPage_Unloaded(object sender, RoutedEventArgs e) => ViewModel.StopCacheRefresh();

    private void RecentSongsList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is RecentPlayEntry entry)
        {
            ViewModel.Play(entry);
        }
    }
}
