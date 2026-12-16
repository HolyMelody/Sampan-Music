using System.Text.Json;
using Microsoft.Extensions.Options;
using UntamedMusicPlayer.AIConfiguration;
using UntamedMusicPlayer.Helpers;
using UntamedMusicPlayer.Models;
using UntamedMusicPlayer.Services;

internal static class Program
{
    private static readonly string TestRoot = Path.Combine(Path.GetTempPath(), "Sampan-ai-settings-persistence-" + Guid.NewGuid().ToString("N"));
    private static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(30);
    private static int _passed;
    private static int _failed;

    private static async Task<int> Main()
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("This harness requires Windows file-sharing semantics.");
            return 2;
        }
        Directory.CreateDirectory(TestRoot);
        Console.WriteLine($"Unique disposable test root (retained for review): {TestRoot}");
        await Run("ordinary and strict raw saves survive a new instance", SaveReload);
        await Run("real AI store batch maps to actual legacy startup keys", BatchMappingReload);
        await Run("invalid batch JSON leaves memory and disk unchanged", InvalidBatchNoOp);
        await Run("strict I/O failure rolls back memory and permits retry", FailureRecovery);
        await Run("corrupt initial file is preserved and cannot be overwritten", CorruptFilePreserved);
        await Run("future, unknown and duplicate AI data are preserved and isolated", InvalidAIStorePreserved);
        await Run("an old delayed ordinary write cannot replace a newer batch", OldOrdinaryWriteRace);
        await Run("a later ordinary write during a batch remains authoritative", LaterOrdinaryWriteRace);
        await Run("concurrent batches reload as one complete key set", ConcurrentBatches);
        Console.WriteLine($"RESULT {_passed} passed / {_failed} failed / {_passed + _failed} cases");
        Console.WriteLine("No WinRT Composite, Credential Locker, UI startup or native audio was exercised.");
        return _failed == 0 ? 0 : 1;
    }

    private static async Task Run(string name, Func<Task> test)
    {
        Json.ResetHooks();
        try { await test(); _passed++; Console.WriteLine($"PASS {name}"); }
        catch (Exception error) { _failed++; Console.Error.WriteLine($"FAIL {name}: {error}"); }
        finally { Json.ResetHooks(); }
    }

    private static (LocalSettingsService Service, string Folder) Create(string name)
    {
        var folder = Path.GetFullPath(Path.Combine(TestRoot, name));
        var root = Path.GetFullPath(TestRoot) + Path.DirectorySeparatorChar;
        if (!folder.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Test path escaped its unique TEMP root.");
        Directory.CreateDirectory(folder);
        return (NewService(folder), folder);
    }

    private static LocalSettingsService NewService(string folder) => new(new TestOptions<LocalSettingsOptions>(new()
    {
        ApplicationDataFolder = folder, // Rooted path overrides the production LocalApplicationData prefix.
        LocalSettingsFile = "LocalSettings.json",
    }));

    private static string SettingsPath(string folder) => Path.Combine(folder, "LocalSettings.json");
    private static Task<string> FileText(string folder) => File.ReadAllTextAsync(SettingsPath(folder));
    private static async Task<Dictionary<string, string>> FileKeys(string folder) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(await FileText(folder)) ?? throw new InvalidDataException();

    private static async Task SaveReload()
    {
        var (service, folder) = Create("save-reload");
        await service.SaveSettingAsync("Ordinary", "独立验证");
        await service.SaveRawJsonSettingAtomicallyAsync("Strict", "{\"value\":42}");
        var reloaded = NewService(folder);
        Equal("独立验证", await reloaded.ReadSettingAsync<string>("Ordinary"));
        Equal(42, JsonDocument.Parse((await reloaded.ReadRawJsonSettingAsync("Strict"))!).RootElement.GetProperty("value").GetInt32());
        var keys = await FileKeys(folder);
        True(keys.ContainsKey("Ordinary") && keys.ContainsKey("Strict"));
        NoTemporaryFiles(folder);
    }

    private static async Task BatchMappingReload()
    {
        var (service, folder) = Create("batch-mapping");
        await service.SaveSettingAsync("UnrelatedTheme", "Dark");
        var snapshot = new AIConfigurationSnapshot
        {
            DeviceCategory = "headphones", Explanation = "Test only",
            NormalizationEnabled = true, TargetLufs = -20, TempoRatio = 1.25, PitchSemitones = -2,
            ReverbMixPercent = 12, EqualizerEnabled = true, PreampDb = -6, AutoHeadroom = false,
            BandsDb = Array.AsReadOnly(new double[] { 1, 2, 3, 4, 5, -1, -2, -3, -4, -5 }),
        };
        await new LocalSettingsAIConfigurationStore(service).SaveAsync(snapshot, CancellationToken.None);
        var reloaded = NewService(folder);
        Equal("Dark", await reloaded.ReadSettingAsync<string>("UnrelatedTheme"));
        Equal(true, await reloaded.ReadSettingAsync<bool>("IsLoudnessNormalizationEnabled"));
        Equal(-20d, await reloaded.ReadSettingAsync<double>("LoudnessTargetLufs"));
        Equal(1.25d, await reloaded.ReadSettingAsync<double>("Speed"));
        Equal(-2d, await reloaded.ReadSettingAsync<double>("PitchSemitones"));
        Equal(12, await reloaded.ReadSettingAsync<int>("ReverbMixPercent"));
        Equal(true, await reloaded.ReadSettingAsync<bool>("IsEqualizerOn"));
        Equal(-6d, await reloaded.ReadSettingAsync<double>("EqualizerPreampDb"));
        Equal(false, await reloaded.ReadSettingAsync<bool>("EqualizerAutoHeadroom"));
        True(snapshot.BandsDb.SequenceEqual((await reloaded.ReadSettingAsync<double[]>("EqualizerBands"))!));
        var stored = (await new LocalSettingsAIConfigurationStore(reloaded).LoadAsync(CancellationToken.None))!;
        Equal(snapshot.DeviceCategory, stored.DeviceCategory);
        Equal(snapshot.Explanation, stored.Explanation);
        Equal(snapshot.TargetLufs, stored.TargetLufs);
        True(snapshot.BandsDb.SequenceEqual(stored.BandsDb));
        Equal(11, (await FileKeys(folder)).Count); // 10 AI/legacy keys plus the unrelated setting.
        NoTemporaryFiles(folder);
    }

    private static async Task InvalidBatchNoOp()
    {
        var (service, folder) = Create("invalid-batch");
        await service.SaveRawJsonSettingAtomicallyAsync("Value", "1");
        var before = await FileText(folder);
        await Throws<JsonException>(() => service.SaveRawJsonSettingsAtomicallyAsync(new Dictionary<string, string>
        { ["Value"] = "2", ["Invalid"] = "{" }));
        Equal(before, await FileText(folder));
        Equal("1", await service.ReadRawJsonSettingAsync("Value"));
        Equal<string?>(null, await service.ReadRawJsonSettingAsync("Invalid"));
    }

    private static async Task FailureRecovery()
    {
        var (service, folder) = Create("failure-recovery");
        await service.SaveRawJsonSettingAtomicallyAsync("Value", "1");
        var before = await FileText(folder);
        using (var held = new FileStream(SettingsPath(folder), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Throws<IOException>(() => service.SaveRawJsonSettingsAtomicallyAsync(new Dictionary<string, string>
            { ["Value"] = "2", ["New"] = "3" }));
        }
        Equal(before, await FileText(folder));
        Equal("1", await service.ReadRawJsonSettingAsync("Value"));
        Equal<string?>(null, await service.ReadRawJsonSettingAsync("New"));
        NoTemporaryFiles(folder);
        await service.SaveRawJsonSettingsAtomicallyAsync(new Dictionary<string, string> { ["Value"] = "4", ["New"] = "5" });
        var reloaded = NewService(folder);
        Equal("4", await reloaded.ReadRawJsonSettingAsync("Value"));
        Equal("5", await reloaded.ReadRawJsonSettingAsync("New"));
    }

    private static async Task CorruptFilePreserved()
    {
        var (service, folder) = Create("corrupt-initial");
        var source = await Fixture("corrupt-localsettings.json");
        await File.WriteAllTextAsync(SettingsPath(folder), source);
        Equal(0, await service.ReadSettingAsync<int>("Missing"));
        await Throws<InvalidDataException>(() => service.ReadRawJsonSettingAsync("AIConfigurationSnapshot"));
        await Throws<InvalidDataException>(() => service.SaveRawJsonSettingAtomicallyAsync("Value", "1"));
        await service.SaveSettingAsync("Ordinary", 2); // Legacy API intentionally swallows errors.
        Equal(source, await FileText(folder));
        NoTemporaryFiles(folder);
    }

    private static async Task InvalidAIStorePreserved()
    {
        foreach (var fixture in new[] { "future-ai-snapshot.json", "unknown-ai-field.json", "duplicate-ai-field.json" })
        {
            var (service, folder) = Create(fixture);
            await service.SaveRawJsonSettingAtomicallyAsync("AIConfigurationSnapshot", await Fixture(fixture));
            var before = await FileText(folder);
            var actualStore = new LocalSettingsAIConfigurationStore(NewService(folder));
            await Throws<InvalidDataException>(() => actualStore.LoadAsync(CancellationToken.None));
            var ai = new AIConfigurationService(new AIConfigurationCodec(), new CaptureOnlyRuntime(), actualStore, new NeverProvider());
            await Throws<InvalidDataException>(() => ai.InitializeAsync());
            True(!string.IsNullOrWhiteSpace(ai.InitializationError));
            Equal(before, await FileText(folder));
        }
    }

    private static async Task OldOrdinaryWriteRace()
    {
        var (service, folder) = Create("old-ordinary-race");
        await service.SaveSettingAsync("Value", "initial");
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Json.BeforeSerialize = async value =>
        {
            if (value is string text && text == "old")
            { blocked.TrySetResult(); await release.Task.WaitAsync(GateTimeout); }
        };
        var ordinary = service.SaveSettingAsync("Value", "old");
        try
        {
            await blocked.Task.WaitAsync(GateTimeout);
            await service.SaveRawJsonSettingAtomicallyAsync("Value", "\"batch\"");
        }
        finally { release.TrySetResult(); await ordinary; }
        Equal("batch", await NewService(folder).ReadSettingAsync<string>("Value"));
    }

    private static async Task LaterOrdinaryWriteRace()
    {
        var (service, folder) = Create("later-ordinary-race");
        await service.SaveSettingAsync("Value", "initial");
        var batchBlocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ordinarySerialized = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Json.BeforeSerialize = async value =>
        {
            if (value is Dictionary<string, string> keys && keys.ContainsKey("RaceMarker"))
            { batchBlocked.TrySetResult(); await releaseBatch.Task.WaitAsync(GateTimeout); }
        };
        Json.AfterSerialize = value =>
        {
            if (value is string text && text == "manual-later") ordinarySerialized.TrySetResult();
            return Task.CompletedTask;
        };
        var batch = service.SaveRawJsonSettingsAtomicallyAsync(new Dictionary<string, string>
        { ["Value"] = "\"batch\"", ["RaceMarker"] = "true" });
        Task ordinary = Task.CompletedTask;
        try
        {
            await batchBlocked.Task.WaitAsync(GateTimeout);
            ordinary = service.SaveSettingAsync("Value", "manual-later");
            await ordinarySerialized.Task.WaitAsync(GateTimeout);
        }
        finally
        {
            releaseBatch.TrySetResult();
            await Task.WhenAll(batch, ordinary);
        }
        // Expected contract, not a known-bug waiver: later manual state must win.
        Equal("manual-later", await NewService(folder).ReadSettingAsync<string>("Value"));
    }

    private static async Task ConcurrentBatches()
    {
        var (service, folder) = Create("concurrent-batches");
        await Task.WhenAll(Enumerable.Range(1, 8).Select(number => service.SaveRawJsonSettingsAtomicallyAsync(new Dictionary<string, string>
        { ["Generation"] = number.ToString(), ["PairedValue"] = (number * 10).ToString() })));
        var reloaded = NewService(folder);
        Equal((await reloaded.ReadSettingAsync<int>("Generation")) * 10, await reloaded.ReadSettingAsync<int>("PairedValue"));
        NoTemporaryFiles(folder);
    }

    private static Task<string> Fixture(string name) => File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    private static void NoTemporaryFiles(string folder) => True(!Directory.EnumerateFiles(folder, "*.tmp").Any());
    private static void True(bool condition) { if (!condition) throw new InvalidOperationException("Assertion failed."); }
    private static void Equal<T>(T expected, T actual)
    { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}; actual {actual}."); }
    private static async Task Throws<T>(Func<Task> action) where T : Exception
    {
        try { await action(); } catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private sealed class CaptureOnlyRuntime : IAIConfigurationRuntime
    {
        public AIConfigurationSnapshot Capture() => new();
        public Task ApplyAsync(AIConfigurationSnapshot snapshot, CancellationToken cancellationToken) => throw new InvalidOperationException("Invalid store must not reach runtime.");
    }
    private sealed class NeverProvider : IAIProvider
    {
        public Task<string> GenerateAsync(AIProviderRequest request, CancellationToken cancellationToken) => throw new InvalidOperationException("No API requests in persistence tests.");
    }
}
