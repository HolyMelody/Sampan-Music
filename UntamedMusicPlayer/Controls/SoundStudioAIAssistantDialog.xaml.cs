using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using UntamedMusicPlayer.AIConfiguration;
using UntamedMusicPlayer.Helpers;
using UntamedMusicPlayer.Services;
using UntamedMusicPlayer.ViewModels;

namespace UntamedMusicPlayer.Controls;

/// <summary>Independent export/import/provider UI. Candidate values stay in preview DTOs until explicit confirmation.</summary>
public sealed partial class SoundStudioAIAssistantDialog : ContentDialog
{
    private const string ProviderId = "openai-compatible";
    private readonly IAIConfigurationService _service;
    private readonly IAIConfigurationCodec _codec;
    private readonly IApiCredentialStore _credentials;
    private string? _nextAction;

    public SoundStudioAIAssistantDialog()
    {
        RequestedTheme = ThemeSelectorService.IsDarkTheme ? ElementTheme.Dark : ElementTheme.Light;
        InitializeComponent();
        _service = App.GetService<IAIConfigurationService>();
        _codec = App.GetService<IAIConfigurationCodec>();
        _credentials = App.GetService<IApiCredentialStore>();
        CloseButtonText = "SoundStudioAI.CloseButtonText".GetLocalized();
        DefaultButton = ContentDialogButton.Close;
        if (_service.InitializationError is not null) ShowInitializationFailure();
    }

    public static async Task RunAsync(XamlRoot root)
    {
        var dialog = new SoundStudioAIAssistantDialog { XamlRoot = root };
        if (dialog._service.InitializationError is not null) dialog.ShowInitializationFailure();
        do
        {
            dialog._nextAction = null;
            await dialog.ShowAsync();
            if (dialog._nextAction == "import")
            {
                try
                {
                    var preview = dialog._service.PreviewImport(dialog.JsonBox.Text);
                    var applied = await dialog.ShowCandidatePreviewAsync(preview);
                    dialog.JsonStatus.Text = (applied ? "SoundStudioAI.Applied" : "SoundStudioAI.Cancelled").GetLocalized();
                }
                catch (Exception ex) { dialog.JsonStatus.Text = SafeError(ex, configurationOperation: true); }
            }
            else if (dialog._nextAction == "request") await dialog.RequestPreviewAsync();
        } while (dialog._nextAction is not null);
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (ShowInitializationFailure()) return;
        try
        {
            var kind = KindBox.SelectedIndex == 1 ? "djPlan" : "soundProfile";
            var version = typeof(App).Assembly.GetName().Version;
            JsonBox.Text = _codec.Export(kind, version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}", _service.CurrentSnapshot);
            JsonStatus.Text = "SoundStudioAI.ExportReady".GetLocalized();
            JsonBox.Focus(FocusState.Programmatic);
        }
        catch (Exception ex) { JsonStatus.Text = SafeError(ex); }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(JsonBox.Text))
        {
            JsonStatus.Text = "SoundStudioAI.NothingToCopy".GetLocalized();
            return;
        }
        try
        {
            var package = new DataPackage();
            package.SetText(JsonBox.Text);
            Clipboard.SetContent(package);
            Clipboard.Flush();
            JsonStatus.Text = "SoundStudioAI.Copied".GetLocalized();
        }
        catch
        {
            JsonBox.IsReadOnly = false;
            JsonBox.SelectAll();
            JsonBox.Focus(FocusState.Programmatic);
            JsonStatus.Text = "SoundStudioAI.CopyFallback".GetLocalized();
        }
    }

    private void ImportPreview_Click(object sender, RoutedEventArgs e)
    {
        if (ShowInitializationFailure()) return;
        _nextAction = "import";
        Hide();
    }

    private async void SaveKey_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ApiKeyBox.Password))
        {
            ApiStatus.Text = "SoundStudioAI.KeyRequired".GetLocalized();
            return;
        }
        try
        {
            await _credentials.SaveAsync(ProviderId, ApiKeyBox.Password, CancellationToken.None);
            ApiKeyBox.Password = string.Empty;
            ApiStatus.Text = "SoundStudioAI.KeySaved".GetLocalized();
        }
        catch (Exception ex) { ApiStatus.Text = SafeError(ex); }
    }

    private void RequestPreview_Click(object sender, RoutedEventArgs e)
    {
        if (ShowInitializationFailure()) return;
        _nextAction = "request";
        Hide();
    }

    private async Task RequestPreviewAsync()
    {
        try
        {
            if (!Uri.TryCreate(EndpointBox.Text.Trim(), UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(endpoint.UserInfo))
            {
                ApiStatus.Text = "SoundStudioAI.EndpointInvalid".GetLocalized();
                return;
            }
            var model = ModelBox.Text.Trim();
            var prompt = PromptBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(prompt))
            {
                ApiStatus.Text = "SoundStudioAI.RequestFieldsRequired".GetLocalized();
                return;
            }
            var kind = KindBox.SelectedIndex == 1 ? "djPlan" : "soundProfile";
            var version = typeof(App).Assembly.GetName().Version;
            var appVersion = version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
            string currentConfigurationJson;
            AIProviderRequest request;
            string requestBody;
            try
            {
                currentConfigurationJson = _codec.Export(kind, appVersion, _service.CurrentSnapshot);
                request = new AIProviderRequest(endpoint, model, prompt, currentConfigurationJson);
                requestBody = OpenAICompatibleProvider.BuildRequestPreview(request);
            }
            catch { ApiStatus.Text = "SoundStudioAI.ContextExportFailed".GetLocalized(); return; }
            var confirm = new ContentDialog
            {
                XamlRoot = XamlRoot, RequestedTheme = RequestedTheme, Style = (Style)Application.Current.Resources["NormalContentDialogStyle"],
                Title = "SoundStudioAI.RequestConfirmTitle".GetLocalized(),
                Content = new ScrollViewer { MaxHeight = 360, Content = new StackPanel { Spacing = 8, Children = {
                    new TextBlock { Text = request.Endpoint.ToString(), TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = "SoundStudioAI.RequestBody".GetLocalized(), TextWrapping = TextWrapping.Wrap },
                    new TextBox { Text = requestBody, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 300 }
                } } },
                PrimaryButtonText = "SoundStudioAI.SendButton".GetLocalized(), CloseButtonText = "SoundStudioAI.CloseButtonText".GetLocalized(), DefaultButton = ContentDialogButton.Close
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
            ApiStatus.Text = "SoundStudioAI.Requesting".GetLocalized();
            using var cancellation = new CancellationTokenSource();
            var progress = new ContentDialog
            {
                XamlRoot = XamlRoot, RequestedTheme = RequestedTheme, Style = (Style)Application.Current.Resources["NormalContentDialogStyle"],
                Title = "SoundStudioAI.Requesting".GetLocalized(),
                Content = new ProgressRing { IsActive = true },
                CloseButtonText = "SoundStudioAI.CancelRequest".GetLocalized(),
            };
            var requestFinished = false;
            progress.CloseButtonClick += (_, _) => cancellation.Cancel();
            progress.Closing += (_, _) => { if (!requestFinished) cancellation.Cancel(); };
            var progressTask = progress.ShowAsync();
            AIConfigurationPreview preview;
            try { preview = await _service.GeneratePreviewAsync(request, cancellation.Token); }
            finally { requestFinished = true; progress.Hide(); await progressTask; }
            cancellation.Token.ThrowIfCancellationRequested();
            var applied = await ShowCandidatePreviewAsync(preview);
            ApiStatus.Text = (applied ? "SoundStudioAI.Applied" : "SoundStudioAI.Cancelled").GetLocalized();
        }
        catch (Exception ex)
        {
            ApiStatus.Text = ex is OperationCanceledException
                ? "SoundStudioAI.CancelledNoPreview".GetLocalized()
                : SafeError(ex, configurationOperation: true);
        }
    }

    private async Task<bool> ShowCandidatePreviewAsync(AIConfigurationPreview preview)
    {
        var warnings = preview.Warnings.ToList();
        if (!preview.CanApply)
        {
            var hasEqChange = preview.Changes.Any(change => change.Field is "EqualizerEnabled" or "PreampDb" or "AutoHeadroom" or "BandsDb");
            var hasDjEvents = preview.Kind == "djPlan" && preview.Candidate.Events is { Count: > 0 };
            var knownReason = warnings.FirstOrDefault(warning => warning.Contains("Pause playback, then create a new preview", StringComparison.Ordinal));
            if (knownReason is not null)
            {
                warnings.Remove(knownReason);
                warnings.Insert(0, (hasEqChange ? "SoundStudioAI.EqPauseRequired" : "SoundStudioAI.UnsupportedChange").GetLocalized());
            }
            else if (hasDjEvents)
            {
                warnings.RemoveAll(warning => warning.Contains("cue", StringComparison.OrdinalIgnoreCase)
                    || warning.Contains("DJ", StringComparison.OrdinalIgnoreCase));
                warnings.Insert(0, "SoundStudioAI.DjUnavailable".GetLocalized());
            }
            else if (warnings.FirstOrDefault(warning => warning.Contains("awaits an observable native result", StringComparison.Ordinal)) is { } nativeReason)
            {
                warnings.Remove(nativeReason);
                warnings.Insert(0, "SoundStudioAI.UnsupportedChange".GetLocalized());
            }
            else if (warnings.Count == 0)
                warnings.Add((hasDjEvents ? "SoundStudioAI.DjUnavailable" : hasEqChange
                    ? "SoundStudioAI.EqPauseRequired" : "SoundStudioAI.UnsupportedChange").GetLocalized());
        }
        if (preview.CanApply) warnings.Add("SoundStudioAI.PauseAndPreview".GetLocalized());
        var viewModel = new SoundStudioPreviewViewModel(
            preview.Id, KindLabel(preview.Kind), preview.BaseRevision, preview.CanApply, preview.Candidate.Explanation ?? string.Empty,
            preview.Changes.Select(change => SoundStudioPreviewChange.FromContractValues(change.Field, change.Before, change.After)).ToArray(),
            warnings.AsReadOnly());
        var dialog = new SoundStudioPreviewDialog(viewModel);
        return await dialog.ShowPreviewAsync(XamlRoot, _service.ApplyAsync);
    }

    private static string KindLabel(string kind) => (kind switch
    {
        "soundProfile" => "SoundStudioAI.Kind_SoundProfile",
        "djPlan" => "SoundStudioAI.Kind_DjPlan",
        _ => "SoundStudioAI.Kind_Unknown",
    }).GetLocalized();

    private bool ShowInitializationFailure()
    {
        if (_service.InitializationError is null) return false;
        JsonStatus.Text = "SoundStudioAI.InitializationFailed".GetLocalized();
        ApiStatus.Text = "SoundStudioAI.InitializationFailed".GetLocalized();
        return true;
    }

    private static string SafeError(Exception ex, bool configurationOperation = false) => (ex switch
    {
        AIConfigurationValidationException => "SoundStudioAI.InvalidConfiguration",
        OperationCanceledException => "SoundStudioAI.RequestCancelled",
        HttpRequestException => "SoundStudioAI.RequestFailed",
        NotSupportedException => "SoundStudioAI.UnsupportedChange",
        AIConfigurationConflictException { InnerException: not null } => "SoundStudioAI.EqConflictRecoveryFailed",
        AIConfigurationConflictException => "SoundStudioAI.ConfigurationConflict",
        AggregateException when configurationOperation => "SoundStudioAI.PersistenceRecoveryFailed",
        IOException or UnauthorizedAccessException when configurationOperation => "SoundStudioAI.PersistenceFailed",
        InvalidOperationException rejected when rejected.Message.Contains("EQ was rejected by the playback engine", StringComparison.Ordinal)
            => "SoundStudioAI.NativeRejected",
        InvalidOperationException paused when paused.Message.Contains("Pause playback, then create a new preview", StringComparison.Ordinal)
            => "SoundStudioAI.EqPauseRequired",
        KeyNotFoundException => "SoundStudioAI.StalePreview",
        _ => "SoundStudioAI.OperationFailed",
    }).GetLocalized();
}
