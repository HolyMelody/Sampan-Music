using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UntamedMusicPlayer.Helpers;
using UntamedMusicPlayer.Services;
using UntamedMusicPlayer.ViewModels;

namespace UntamedMusicPlayer.Controls;

/// <summary>
/// Displays an already validated candidate. The dialog only returns whether the user confirmed;
/// its bindings never write Settings or playback state. The caller may apply the preview token.
/// </summary>
public sealed partial class SoundStudioPreviewDialog : ContentDialog
{
    public SoundStudioPreviewViewModel ViewModel { get; }

    public SoundStudioPreviewDialog(SoundStudioPreviewViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        RequestedTheme = ThemeSelectorService.IsDarkTheme ? ElementTheme.Dark : ElementTheme.Light;
        InitializeComponent();
        IsPrimaryButtonEnabled = ViewModel.CanApply;
        PrimaryButtonText = "SoundStudioPreview.PrimaryButtonText".GetLocalized();
        CloseButtonText = "SoundStudioPreview.CloseButtonText".GetLocalized();
        DefaultButton = ContentDialogButton.Close;
    }

    public async Task<bool> ShowPreviewAsync(
        XamlRoot xamlRoot,
        Func<Guid, CancellationToken, Task<long>> applyAsync,
        CancellationToken cancellationToken = default)
    {
        XamlRoot = xamlRoot ?? throw new ArgumentNullException(nameof(xamlRoot));
        ArgumentNullException.ThrowIfNull(applyAsync);
        if (await ShowAsync() != ContentDialogResult.Primary || !ViewModel.CanApply) return false;

        await applyAsync(ViewModel.Id, cancellationToken);
        return true;
    }
}
