using System.Net;
using System.Text;
using System.Text.Json;
using UntamedMusicPlayer.AIConfiguration;
using UntamedMusicPlayer.Contracts.Services;

internal static class Program
{
    private static int _passed;

    private static async Task<int> Main()
    {
        await Run("valid profile preview is immutable and merged", ValidProfilePreview);
        await Run("malformed, unknown, duplicate, missing, and future JSON rejected", StrictJson);
        await Run("numeric bounds and filter count enforced", NumericBounds);
        await Run("DJ kind and named event combinations enforced", DjPlanValidation);
        await Run("export omits identity and library data", ExportPrivacy);
        await Run("cancel and invalid input have no side effects", CancellationAndFailureNoOp);
        await Run("apply, undo, persistence reload, and first-run migration", ApplyUndoReload);
        await Run("local settings snapshot round-trip is versioned and strict", LocalSettingsStoreRoundTrip);
        await Run("preview token becomes stale after external state changes", StalePreview);
        await Run("manual changes during save survive apply and undo", ConcurrentSaveConflict);
        await Run("API provider is user-triggered and returns text for the shared validator", ProviderRoundTrip);
        Console.WriteLine($"PASS {_passed}/11 AI configuration checks");
        return 0;
    }

    private static async Task Run(string name, Func<Task> test)
    {
        await test();
        _passed++;
        Console.WriteLine($"PASS {name}");
    }

    private static async Task ValidProfilePreview()
    {
        var (service, _, _) = await CreateService();
        const string json = """{"kind":"soundProfile","schemaVersion":1,"appVersion":"0.5.29","preferences":{"normalizationEnabled":true,"targetLufs":-16},"eq":{"enabled":true,"bandsDb":[1,0,0,0,0,0,0,0,0,0]}}""";
        var preview = service.PreviewImport(json);
        Equal("soundProfile", preview.Kind);
        Equal(0L, preview.BaseRevision);
        Equal(false, preview.Current.NormalizationEnabled);
        Equal(true, preview.Candidate.NormalizationEnabled);
        Equal(-18d, preview.Current.TargetLufs);
        Equal(-16d, preview.Candidate.TargetLufs);
        Equal(1d, preview.Candidate.BandsDb[0]);
        Equal(10, preview.Candidate.BandsDb.Count);
        Throws<NotSupportedException>(() => ((IList<double>)preview.Candidate.BandsDb)[0] = 9);
    }

    private static Task StrictJson()
    {
        var codec = new AIConfigurationCodec();
        var baseline = Snapshot();
        Reject(codec, baseline, """{"kind":"soundProfile","schemaVersion":1,"appVersion":"0.5.29",}""");
        Reject(codec, baseline, """{"kind":"soundProfile","kind":"djPlan","schemaVersion":1,"appVersion":"0.5.29","preferences":{"normalizationEnabled":true}}""");
        Reject(codec, baseline, """{"kind":"soundProfile","schemaVersion":1,"appVersion":"0.5.29","mystery":true}""");
        Reject(codec, baseline, """{"kind":"soundProfile","schemaVersion":1,"appVersion":"0.5.29","eq":{"enabled":true,"enabled":false}}""");
        Reject(codec, baseline, """{"kind":"soundProfile","schemaVersion":99,"appVersion":"0.5.29","preferences":{"normalizationEnabled":true}}""");
        Reject(codec, baseline, """{"schemaVersion":1,"appVersion":"0.5.29","preferences":{"normalizationEnabled":true}}""");
        Reject(codec, baseline, """{"kind":"SoundProfile","schemaVersion":1,"appVersion":"0.5.29","preferences":{"normalizationEnabled":true}}""");
        Reject(codec, baseline, """{"kind":"soundProfile","schemaVersion":1,"appVersion":"0.5.29","preferences":{"normalizationEnabled":true,"unknown":1}}""");
        Throws<AIConfigurationValidationException>(() => codec.PreviewImport(new string(' ', AIConfigurationCodec.MaximumDocumentBytes + 1), baseline, 0));
        return Task.CompletedTask;
    }

    private static Task NumericBounds()
    {
        var codec = new AIConfigurationCodec();
        var baseline = Snapshot();
        Reject(codec, baseline, Profile(""" "effects":{"tempoRatio":0.249}"""));
        Reject(codec, baseline, Profile(""" "effects":{"pitchSemitones":6.01}"""));
        Reject(codec, baseline, Profile(""" "effects":{"reverbMixPercent":61}"""));
        Reject(codec, baseline, Profile(""" "preferences":{"targetLufs":-4.9}"""));
        Reject(codec, baseline, Profile(""" "eq":{"preampDb":0.1}"""));
        Reject(codec, baseline, Profile(""" "eq":{"bandsDb":[0,0,0,0,0,0,0,0,0,12.01]}"""));
        Reject(codec, baseline, Profile(""" "eq":{"bandsDb":[0,0,0,0,0,0,0,0,0]}"""));
        Reject(codec, baseline, Profile(""" "device":{"category":"USB DAC 1234"}"""));
        Reject(codec, baseline, Profile(""" "effects":{"tempoRatio":1e999}"""));
        Reject(codec, baseline, Profile(""" "output":{"exclusiveMode":true}"""));
        Reject(codec, baseline, Profile(""" "eq":{"frequencyHz":100}"""));
        return Task.CompletedTask;
    }

    private static Task DjPlanValidation()
    {
        var codec = new AIConfigurationCodec();
        var baseline = Snapshot();
        var preview = codec.PreviewImport(DjPlan("""[{"atSeconds":0,"operation":"setTempoRatio","value":1.1},{"atSeconds":0.25,"operation":"setEqBandDb","bandIndex":9,"value":-2}]"""), baseline, 0);
        Equal(2, preview.Candidate.Events!.Count);
        Reject(codec, baseline, Profile(""" "events":[{"atSeconds":0,"operation":"setTempoRatio","value":1}]"""));
        Reject(codec, baseline, DjPlan("[]"));
        Reject(codec, baseline, DjPlan("""[{"atSeconds":0,"operation":"runScript","value":1}]"""));
        Reject(codec, baseline, DjPlan("""[{"atSeconds":0,"operation":"setEqBandDb","value":1}]"""));
        Reject(codec, baseline, DjPlan("""[{"atSeconds":0,"operation":"setTempoRatio","bandIndex":1,"value":1}]"""));
        Reject(codec, baseline, DjPlan("""[{"atSeconds":0,"operation":"setTempoRatio","value":1},{"atSeconds":0.1,"operation":"setPitchSemitones","value":0}]"""));
        var tooMany = "[" + string.Join(",", Enumerable.Range(0, 65).Select(index => $$"""{"atSeconds":{{index * 0.25}},"operation":"setPitchSemitones","value":0}""")) + "]";
        Reject(codec, baseline, DjPlan(tooMany));
        return Task.CompletedTask;
    }

    private static Task ExportPrivacy()
    {
        var codec = new AIConfigurationCodec();
        var json = codec.Export("soundProfile", "0.5.29", Snapshot() with
        {
            DeviceCategory = "headphones",
            Explanation = "should not export by default",
        });
        foreach (var forbidden in new[] { "songTitle", "artistName", "lyrics", "path", "history", "token", "username", "serialNumber", "headphones", "should not export" })
            False(json.Contains(forbidden, StringComparison.OrdinalIgnoreCase), $"Unexpected export field: {forbidden}");
        using var parsed = JsonDocument.Parse(json);
        Equal("soundProfile", parsed.RootElement.GetProperty("kind").GetString());
        return Task.CompletedTask;
    }

    private static async Task CancellationAndFailureNoOp()
    {
        var (service, runtime, store) = await CreateService();
        var before = runtime.Capture();
        var writes = store.SaveCount;
        Throws<AIConfigurationValidationException>(() => service.PreviewImport(Profile(""" "eq":{"bandsDb":[1,2]}""")));
        Equal(before, runtime.Capture());
        Equal(writes, store.SaveCount);

        var preview = service.PreviewImport(Profile(""" "preferences":{"normalizationEnabled":true}"""));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await ThrowsAsync<OperationCanceledException>(() => service.ApplyAsync(preview.Id, cancellation.Token));
        Equal(before, runtime.Capture());
        Equal(writes, store.SaveCount);

        var persistenceFailurePreview = service.PreviewImport(Profile(""" "preferences":{"normalizationEnabled":true}"""));
        store.FailNextSave = true;
        await ThrowsAsync<InvalidOperationException>(() => service.ApplyAsync(persistenceFailurePreview.Id));
        Equal(before, runtime.Capture());
        Equal(before, store.Value);

        var runtimeFailurePreview = service.PreviewImport(Profile(""" "preferences":{"normalizationEnabled":true}"""));
        runtime.PartiallyFailNextApply = true;
        await ThrowsAsync<InvalidOperationException>(() => service.ApplyAsync(runtimeFailurePreview.Id));
        Equal(before, runtime.Capture());
        Equal(before, store.Value);

        var doubleFailurePreview = service.PreviewImport(Profile(""" "preferences":{"normalizationEnabled":true}"""));
        runtime.PartiallyFailNextApply = true;
        store.FailAtSaveCount = store.SaveCount + 2;
        var rollbackFailure = await ThrowsAsync<AggregateException>(() => service.ApplyAsync(doubleFailurePreview.Id));
        True(rollbackFailure.InnerExceptions.Count >= 2);
        Equal(before, runtime.Capture());

        var nonApplicablePlan = service.PreviewImport(DjPlan("""[{"atSeconds":0,"operation":"setTempoRatio","value":1.1}]"""));
        False(nonApplicablePlan.CanApply);
        True(nonApplicablePlan.Warnings.Count > 0);
        var savesBeforePlan = store.SaveCount;
        await ThrowsAsync<NotSupportedException>(() => service.ApplyAsync(nonApplicablePlan.Id));
        Equal(savesBeforePlan, store.SaveCount);
    }

    private static async Task ApplyUndoReload()
    {
        var (service, runtime, store) = await CreateService();
        var before = runtime.Capture();
        var preview = service.PreviewImport(Profile(""" "preferences":{"normalizationEnabled":true},"effects":{"tempoRatio":1.25}"""));
        Equal(1L, await service.ApplyAsync(preview.Id));
        True(runtime.Capture().NormalizationEnabled);
        Equal(1.25d, runtime.Capture().TempoRatio);
        Equal(runtime.Capture(), store.Value);
        Equal(2L, await service.UndoAsync());
        Equal(before, runtime.Capture());
        Equal(before, store.Value);

        var metadataPreview = service.PreviewImport(Profile(" \"device\":{\"category\":\"headphones\"},\"explanation\":\"Neutral profile\""));
        await service.ApplyAsync(metadataPreview.Id);
        Equal("headphones", service.CurrentSnapshot.DeviceCategory);
        Equal("Neutral profile", service.CurrentSnapshot.Explanation);
        Equal(4L, await service.UndoAsync());

        var changedPreview = service.PreviewImport(Profile(""" "preferences":{"normalizationEnabled":true}"""));
        await service.ApplyAsync(changedPreview.Id);
        runtime.Set(runtime.Capture() with { TargetLufs = -17 });
        await ThrowsAsync<InvalidOperationException>(() => service.UndoAsync());
        Equal(-17d, runtime.Capture().TargetLufs);

        var persisted = Snapshot() with { NormalizationEnabled = true, TempoRatio = 1.5 };
        await store.SaveAsync(persisted, CancellationToken.None);
        // Existing Sampan settings remain authoritative so manual edits through ordinary
        // settings controls survive restart; startup reconciles the snapshot store from them.
        var reloadedRuntime = new FakeRuntime(persisted);
        var reloadedService = new AIConfigurationService(new AIConfigurationCodec(), reloadedRuntime, store, new FakeProvider("{}"));
        await reloadedService.InitializeAsync();
        Equal(persisted, reloadedRuntime.Capture());
        Equal(persisted, store.Value);

        var migratedRuntime = new FakeRuntime(Snapshot());
        var emptyStore = new FakeStore();
        var migrated = new AIConfigurationService(new AIConfigurationCodec(), migratedRuntime, emptyStore, new FakeProvider("{}"));
        await migrated.InitializeAsync();
        Equal(migratedRuntime.Capture(), emptyStore.Value);
        Equal(1, emptyStore.SaveCount);
    }

    private static async Task LocalSettingsStoreRoundTrip()
    {
        var settings = new FakeLocalSettings();
        var store = new LocalSettingsAIConfigurationStore(settings);
        var snapshot = Snapshot() with { NormalizationEnabled = true, TargetLufs = -20 };
        await store.SaveAsync(snapshot, CancellationToken.None);
        True(settings.RawJson!.Contains("storeVersion", StringComparison.Ordinal));
        Equal(snapshot, await store.LoadAsync(CancellationToken.None));
        Equal("-20", settings.Values["LoudnessTargetLufs"]);
        Equal("true", settings.Values["IsLoudnessNormalizationEnabled"]);
        Equal("[0,0,0,0,0,0,0,0,0,0]", settings.Values["EqualizerBands"]);

        settings.RawJson = """{"storeVersion":99,"snapshot":{}}""";
        await ThrowsAsync<InvalidDataException>(() => store.LoadAsync(CancellationToken.None));
    }

    private static async Task StalePreview()
    {
        var (service, runtime, _) = await CreateService();
        var preview = service.PreviewImport(Profile(""" "preferences":{"normalizationEnabled":true}"""));
        runtime.Set(Snapshot() with { TargetLufs = -20 });
        await ThrowsAsync<InvalidOperationException>(() => service.ApplyAsync(preview.Id));
        False(runtime.Capture().NormalizationEnabled);
        Equal(-20d, runtime.Capture().TargetLufs);
    }

    private static async Task ConcurrentSaveConflict()
    {
        var (service, runtime, store) = await CreateService();
        var preview = service.PreviewImport(Profile(""" "preferences":{"targetLufs":-20}"""));
        store.OnSave = () => runtime.Set(runtime.Capture() with { TargetLufs = -17 });
        await ThrowsAsync<AIConfigurationConflictException>(() => service.ApplyAsync(preview.Id));
        Equal(-17d, runtime.Capture().TargetLufs);
        Equal(-17d, store.Value!.TargetLufs);
        preview = service.PreviewImport(Profile(""" "preferences":{"targetLufs":-20}"""));
        await service.ApplyAsync(preview.Id);
        store.OnSave = () => runtime.Set(runtime.Capture() with { TargetLufs = -16 });
        await ThrowsAsync<AIConfigurationConflictException>(() => service.UndoAsync());
        Equal(-16d, runtime.Capture().TargetLufs);
        Equal(-16d, store.Value!.TargetLufs);
    }

    private static async Task ProviderRoundTrip()
    {
        const string document = """{"kind":"soundProfile","schemaVersion":1,"appVersion":"0.5.29","preferences":{"normalizationEnabled":true}}""";
        var response = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = document } } } });
        var handler = new RecordingHandler(response);
        using var client = new HttpClient(handler);
        var provider = new OpenAICompatibleProvider(client, new FakeCredentials("test-secret"));
        var service = new AIConfigurationService(new AIConfigurationCodec(), new FakeRuntime(Snapshot()), new FakeStore(), provider);
        await service.InitializeAsync();
        var preview = await service.GeneratePreviewAsync(new(new Uri("https://example.invalid/v1/chat/completions"), "test-model", "make a profile"), CancellationToken.None);
        True(preview.Candidate.NormalizationEnabled);
        Equal("Bearer", handler.AuthorizationScheme);
        Equal("test-secret", handler.AuthorizationParameter);
        True(handler.Body.Contains("make a profile", StringComparison.Ordinal));
        Equal(OpenAICompatibleProvider.BuildRequestPreview(new(new Uri("https://example.invalid/v1/chat/completions"), "test-model", "make a profile")), handler.Body);
        False(handler.Body.Contains("songTitle", StringComparison.OrdinalIgnoreCase));
        await ThrowsAsync<ArgumentException>(() => provider.GenerateAsync(new(new Uri("http://example.invalid"), "model", "prompt"), CancellationToken.None));
    }

    private static async Task<(AIConfigurationService Service, FakeRuntime Runtime, FakeStore Store)> CreateService()
    {
        var runtime = new FakeRuntime(Snapshot());
        var store = new FakeStore();
        var service = new AIConfigurationService(new AIConfigurationCodec(), runtime, store, new FakeProvider("{}"));
        await service.InitializeAsync();
        return (service, runtime, store);
    }

    private static AIConfigurationSnapshot Snapshot() => new()
    {
        BandsDb = Array.AsReadOnly(new double[10]),
        TargetLufs = -18,
        TempoRatio = 1,
        PitchSemitones = 0,
        AutoHeadroom = true,
    };

    private static string Profile(string section) => $$"""{"kind":"soundProfile","schemaVersion":1,"appVersion":"0.5.29",{{section}}}""";
    private static string DjPlan(string events) => $$"""{"kind":"djPlan","schemaVersion":1,"appVersion":"0.5.29","events":{{events}}}""";

    private static void Reject(IAIConfigurationCodec codec, AIConfigurationSnapshot snapshot, string json) =>
        Throws<AIConfigurationValidationException>(() => codec.PreviewImport(json, snapshot, 0));

    private static void True(bool value, string? message = null)
    {
        if (!value) throw new InvalidOperationException(message ?? "Expected true.");
    }

    private static void False(bool value, string? message = null) => True(!value, message ?? "Expected false.");

    private static void Equal<T>(T expected, T actual)
    {
        if (expected is AIConfigurationSnapshot expectedSnapshot && actual is AIConfigurationSnapshot actualSnapshot)
        {
            if (expectedSnapshot with { BandsDb = Array.Empty<double>() } != actualSnapshot with { BandsDb = Array.Empty<double>() }
                || !expectedSnapshot.BandsDb.SequenceEqual(actualSnapshot.BandsDb))
                throw new InvalidOperationException($"Expected snapshots to match, got {expectedSnapshot} and {actualSnapshot}.");
            return;
        }
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}, got {actual}.");
    }

    private static void Throws<TException>(Action action) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    private static async Task<TException> ThrowsAsync<TException>(Func<Task> action) where TException : Exception
    {
        try { await action(); }
        catch (TException ex) { return ex; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    private sealed class FakeRuntime(AIConfigurationSnapshot state) : IAIConfigurationRuntime
    {
        private AIConfigurationSnapshot _state = state;
        public bool PartiallyFailNextApply { get; set; }
        public AIConfigurationSnapshot Capture() => _state;
        public Task ApplyAsync(AIConfigurationSnapshot snapshot, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _state = snapshot with { DeviceCategory = null, Explanation = null, Events = null };
            if (PartiallyFailNextApply)
            {
                PartiallyFailNextApply = false;
                throw new InvalidOperationException("Simulated partial runtime failure.");
            }
            return Task.CompletedTask;
        }
        public void Set(AIConfigurationSnapshot snapshot) => _state = snapshot;
    }

    private sealed class FakeStore : IAIConfigurationStore
    {
        public AIConfigurationSnapshot? Value { get; private set; }
        public int SaveCount { get; private set; }
        public bool FailNextSave { get; set; }
        public int? FailAtSaveCount { get; set; }
        public Action? OnSave { get; set; }
        public Task<AIConfigurationSnapshot?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(Value);
        public Task SaveAsync(AIConfigurationSnapshot snapshot, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FailNextSave)
            {
                FailNextSave = false;
                throw new InvalidOperationException("Simulated persistence failure.");
            }
            if (FailAtSaveCount == SaveCount + 1)
            {
                FailAtSaveCount = null;
                throw new InvalidOperationException("Simulated rollback persistence failure.");
            }
            Value = snapshot;
            SaveCount++;
            var action = OnSave;
            OnSave = null;
            action?.Invoke();
            return Task.CompletedTask;
        }
    }

    private sealed class FakeLocalSettings : ILocalSettingsService
    {
        public string? RawJson { get; set; }
        public Dictionary<string, string> Values { get; } = [];
        public Task<T?> ReadSettingAsync<T>(string key) => Task.FromResult(default(T));
        public Task SaveSettingAsync<T>(string key, T value) => Task.CompletedTask;
        public Task<string?> ReadRawJsonSettingAsync(string key) => Task.FromResult(RawJson);
        public Task SaveRawJsonSettingAtomicallyAsync(string key, string json)
        {
            RawJson = json;
            return Task.CompletedTask;
        }
        public Task SaveRawJsonSettingsAtomicallyAsync(IReadOnlyDictionary<string, string> values)
        {
            foreach (var pair in values) Values[pair.Key] = pair.Value;
            RawJson = values["AIConfigurationSnapshot"];
            return Task.CompletedTask;
        }
    }

    private sealed class FakeProvider(string json) : IAIProvider
    {
        public Task<string> GenerateAsync(AIProviderRequest request, CancellationToken cancellationToken) => Task.FromResult(json);
    }

    private sealed class FakeCredentials(string key) : IApiCredentialStore
    {
        public Task SaveAsync(string providerId, string apiKey, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<string?> GetAsync(string providerId, CancellationToken cancellationToken) => Task.FromResult<string?>(key);
        public Task RemoveAsync(string providerId, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class RecordingHandler(string responseBody) : HttpMessageHandler
    {
        public string? AuthorizationScheme { get; private set; }
        public string? AuthorizationParameter { get; private set; }
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            AuthorizationScheme = request.Headers.Authorization?.Scheme;
            AuthorizationParameter = request.Headers.Authorization?.Parameter;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json"),
            };
        }
    }
}
