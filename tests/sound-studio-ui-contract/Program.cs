// UI-boundary mock and static source checks. Never loads WinUI, opens a socket, uses real
// credentials/storage, or invokes audio. Passing this fixture cannot establish product runtime safety.
using System.Text.Json;
using UntamedMusicPlayer.AIConfiguration;

internal static class Program
{
    private const string Valid = """{"kind":"soundProfile","schemaVersion":1,"appVersion":"0.5.29","eq":{"preampDb":-3}}""";
    private static string _repo = "";

    private static async Task Main(string[] args)
    {
        _repo = FindRepository(args.FirstOrDefault());
        SourceBoundaryChecks();
        await ConfirmationBoundaryMock();
        await SharedValidationPath();
        RequestContextAndPrivacy();
        Console.WriteLine("PASS: static UI source contracts and UI-boundary mocks only; no real WinUI, network, credential store, persistence, or audio validation.");
    }

    private static void SourceBoundaryChecks()
    {
        var assistant = Read("UntamedMusicPlayer/Controls/SoundStudioAIAssistantDialog.xaml.cs");
        var dialog = Read("UntamedMusicPlayer/Controls/SoundStudioPreviewDialog.xaml.cs");
        var request = Between(assistant, "private async Task RequestPreviewAsync()", "private async Task<bool> ShowCandidatePreviewAsync");
        var import = Between(assistant, "public static async Task RunAsync", "private void Export_Click");
        Has(dialog, "IsPrimaryButtonEnabled = ViewModel.CanApply;", "CanApply=false disables the confirmation button");
        InOrder(dialog, "if (await ShowAsync() != ContentDialogResult.Primary || !ViewModel.CanApply) return false;", "await applyAsync(ViewModel.Id, cancellationToken);", "cancel/blocked confirmation returns before Apply");
        Check(Count(dialog, "await applyAsync(") == 1, "preview dialog has a single confirmed Apply site");
        Has(assistant, "return await dialog.ShowPreviewAsync(XamlRoot, _service.ApplyAsync);", "UI routes Apply through the confirmation dialog");
        Check(!assistant.Contains("await _service.ApplyAsync(", StringComparison.Ordinal), "assistant never applies before confirmation");
        Has(import, "dialog._service.PreviewImport(dialog.JsonBox.Text)", "pasted JSON enters the service validator");
        InOrder(request, "if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;", "_service.GeneratePreviewAsync(request, cancellation.Token)", "send confirmation precedes generation");
        Has(request, "progress.CloseButtonClick += (_, _) => cancellation.Cancel();", "cancel button cancels the request");
        Has(request, "progress.Closing += (_, _) => { if (!requestFinished) cancellation.Cancel(); };", "dismissal cancels before close animation completes");
        InOrder(request, "cancellation.Token.ThrowIfCancellationRequested();", "await ShowCandidatePreviewAsync(preview)", "late successful response after cancel cannot display candidate preview");
        InOrder(request, "_codec.Export(kind, appVersion, _service.CurrentSnapshot)", "new AIProviderRequest(endpoint, model, prompt, currentConfigurationJson)", "current snapshot is exported before request creation");
        Has(request, "KindBox.SelectedIndex == 1 ? \"djPlan\" : \"soundProfile\"", "selected kind controls current context");
        Has(request, "typeof(App).Assembly.GetName().Version", "context uses the actual assembly version");
        InOrder(request, "OpenAICompatibleProvider.BuildRequestPreview(request)", "_service.GeneratePreviewAsync(request, cancellation.Token)", "preview and send share one request");
        Check(Count(request, "new AIProviderRequest(") == 1, "no recapture of settings after send confirmation");
        Has(Read("UntamedMusicPlayer/Strings/en/Resources.resw"), "current sound settings are included and sent to the selected API", "English copy discloses configuration upload");
        Has(Read("UntamedMusicPlayer/Strings/zh-Hans/Resources.resw"), "当前声音设置会一并发送给你选择的 API", "Chinese copy discloses configuration upload");
        Has(Read("UntamedMusicPlayer/Strings/en/Resources.resw"), "Beat grids, quantized loop/roll, manual cues and filter sweep are unavailable", "English DJ copy discloses unavailable operations");
        Has(Read("UntamedMusicPlayer/Strings/zh-Hans/Resources.resw"), "节拍网格、量化循环/Roll、手动 Cue 的实际输出精度和滤波扫频尚未验证，暂不可用", "Chinese DJ copy discloses unavailable operations");
    }

    private static async Task ConfirmationBoundaryMock()
    {
        var fixture = await Create(Valid);
        var preview = fixture.Service.PreviewImport(Valid);
        Check(fixture.Runtime.ApplyCount == 0 && fixture.Store.Saves == 0, "preparing preview has no Apply/persistence side effect");
        await ConfirmMock(preview, confirmed: false, fixture.Service);
        Check(fixture.Runtime.ApplyCount == 0 && fixture.Store.Saves == 0, "cancel does not apply");
        await ConfirmMock(preview with { CanApply = false }, confirmed: true, fixture.Service);
        Check(fixture.Runtime.ApplyCount == 0 && fixture.Store.Saves == 0, "blocked candidate remains unapplied in UI mock");
        await ConfirmMock(preview, confirmed: true, fixture.Service);
        Check(fixture.Runtime.ApplyCount == 1, "explicit accepted confirmation invokes Apply once in UI mock");

        // A provider that ignores cancellation illustrates why UI must check again before displaying.
        using var cancellation = new CancellationTokenSource();
        var displayed = false;
        cancellation.Cancel();
        try
        {
            await Task.FromResult(preview);
            cancellation.Token.ThrowIfCancellationRequested();
            displayed = true;
        }
        catch (OperationCanceledException) { }
        Check(!displayed, "UI mock discards late completed preview after cancellation");
    }

    private static async Task SharedValidationPath()
    {
        string[] rejected = [
            "{",
            """{"kind":"soundProfile","schemaVersion":1,"appVersion":"0.5.29","eq":{"preampDb":1}}""",
            """{"kind":"soundProfile","schemaVersion":99,"appVersion":"0.5.29","eq":{"preampDb":-3}}"""
        ];
        foreach (var json in rejected)
        {
            var fixture = await Create(json);
            RejectSync(() => fixture.Service.PreviewImport(json));
            await RejectAsync(() => fixture.Service.GeneratePreviewAsync(new(new Uri("https://example.invalid/v1/chat/completions"), "mock", "test"), CancellationToken.None));
            Check(fixture.Provider.Calls == 1, "generated input traverses fake provider then real service validation");
            Check(fixture.Runtime.ApplyCount == 0 && fixture.Store.Saves == 0, "invalid/future input through both service entry points leaves state untouched");
        }
    }

    private static void RequestContextAndPrivacy()
    {
        var codec = new AIConfigurationCodec();
        var current = new AIConfigurationSnapshot
        {
            PreampDb = -4,
            DeviceCategory = "headphones",
            Explanation = "private-marker C:/private/music.wav secret-key-marker"
        };
        var context = codec.Export("soundProfile", "0.5.29", current);
        var request = new AIProviderRequest(new Uri("https://example.invalid/v1/chat/completions"), "mock-model", "Warm vocals", context);
        var body = OpenAICompatibleProvider.BuildRequestPreview(request);
        using var document = JsonDocument.Parse(body);
        var messages = document.RootElement.GetProperty("messages").EnumerateArray().Select(x => x.GetProperty("content").GetString() ?? "").ToArray();
        Check(messages.Any(x => x.Contains(context, StringComparison.Ordinal)), "actual body builder includes the exact minimum exported context");
        Check(messages.Any(x => x.Contains(request.Prompt, StringComparison.Ordinal)), "actual body builder retains the prompt");
        Check(!body.Contains("secret-key-marker", StringComparison.Ordinal) && !body.Contains("C:/private", StringComparison.Ordinal) && !body.Contains("private-marker", StringComparison.Ordinal), "body omits excluded snapshot explanation/path/secret sentinels");
        using var minimal = JsonDocument.Parse(context);
        var root = minimal.RootElement;
        Check(root.GetProperty("kind").GetString() == "soundProfile" && root.GetProperty("schemaVersion").GetInt32() == 1, "context preserves selected kind and current schema");
        Check(root.GetProperty("appVersion").GetString() == "0.5.29" && root.GetProperty("eq").GetProperty("preampDb").GetDouble() == -4, "context includes version and current audio values");
        Check(AbsentOrNull(root, "device") && AbsentOrNull(root, "explanation") && AbsentOrNull(root, "output"), "minimum export excludes optional context and output values");
        Check(!document.RootElement.TryGetProperty("apiKey", out _) && !document.RootElement.TryGetProperty("Authorization", out _), "preview body contains no credential field/header");
        // User-entered prompt text is not redacted; this fixture asserts only app-added context privacy.
    }

    private static async Task ConfirmMock(AIConfigurationPreview preview, bool confirmed, IAIConfigurationService service)
    {
        if (confirmed && preview.CanApply) await service.ApplyAsync(preview.Id);
    }

    private static async Task<(AIConfigurationService Service, FakeRuntime Runtime, FakeStore Store, FakeProvider Provider)> Create(string response)
    {
        var runtime = new FakeRuntime();
        var store = new FakeStore();
        var provider = new FakeProvider(response);
        var service = new AIConfigurationService(new AIConfigurationCodec(), runtime, store, provider);
        await service.InitializeAsync();
        store.Saves = 0; // First-run initialization is outside the UI confirmation boundary.
        return (service, runtime, store, provider);
    }

    private static void RejectSync(Func<AIConfigurationPreview> operation)
    {
        try { _ = operation(); }
        catch (AIConfigurationValidationException) { return; }
        throw new InvalidOperationException("Expected service validation rejection.");
    }

    private static async Task RejectAsync(Func<Task<AIConfigurationPreview>> operation)
    {
        try { _ = await operation(); }
        catch (AIConfigurationValidationException) { return; }
        throw new InvalidOperationException("Expected service validation rejection.");
    }

    private sealed class FakeRuntime : IAIConfigurationRuntime
    {
        private AIConfigurationSnapshot _value = new();
        public int ApplyCount { get; private set; }
        public AIConfigurationSnapshot Capture() => _value;
        public Task ApplyAsync(AIConfigurationSnapshot snapshot, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ApplyCount++;
            _value = snapshot;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStore : IAIConfigurationStore
    {
        public int Saves { get; set; }
        public Task<AIConfigurationSnapshot?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<AIConfigurationSnapshot?>(null);
        public Task SaveAsync(AIConfigurationSnapshot snapshot, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Saves++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeProvider(string response) : IAIProvider
    {
        public int Calls { get; private set; }
        public Task<string> GenerateAsync(AIProviderRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(response);
        }
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    private static bool AbsentOrNull(JsonElement root, string name) => !root.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null;
    private static void Has(string source, string expected, string description) => Check(source.Contains(expected, StringComparison.Ordinal), description);
    private static void InOrder(string source, string first, string second, string description)
    {
        var a = source.IndexOf(first, StringComparison.Ordinal);
        var b = source.IndexOf(second, StringComparison.Ordinal);
        Check(a >= 0 && b > a, description);
    }
    private static int Count(string source, string token) => source.Split(token, StringSplitOptions.None).Length - 1;
    private static string Between(string source, string start, string end)
    {
        var a = source.IndexOf(start, StringComparison.Ordinal);
        var b = source.IndexOf(end, a + start.Length, StringComparison.Ordinal);
        Check(a >= 0 && b > a, "Source method boundaries exist");
        return source[a..b];
    }
    private static string Read(string path) => File.ReadAllText(Path.Combine(_repo, path));
    private static string FindRepository(string? supplied)
    {
        if (supplied is not null) return Path.GetFullPath(supplied);
        for (var d = new DirectoryInfo(Directory.GetCurrentDirectory()); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "UntamedMusicPlayer", "UntamedMusicPlayer.csproj"))) return d.FullName;
        throw new DirectoryNotFoundException("Pass the repository root or run from inside the repository.");
    }
}
