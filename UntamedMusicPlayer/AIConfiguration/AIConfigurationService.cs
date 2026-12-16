namespace UntamedMusicPlayer.AIConfiguration;

public interface IAIConfigurationRuntime
{
    AIConfigurationSnapshot Capture();
    Task ApplyAsync(AIConfigurationSnapshot snapshot, CancellationToken cancellationToken);
    string? GetApplyBlockReason(AIConfigurationSnapshot current, AIConfigurationSnapshot candidate) => null;
    Task ApplyIfUnchangedAsync(AIConfigurationSnapshot expected, AIConfigurationSnapshot candidate, CancellationToken cancellationToken)
    {
        if (!AIConfigurationService.SameRuntimeSnapshot(expected, Capture()))
            throw new AIConfigurationConflictException();
        return ApplyAsync(candidate, cancellationToken);
    }
}

public sealed class AIConfigurationConflictException(Exception? innerException = null)
    : InvalidOperationException("The configuration changed while the transaction was being prepared.", innerException);

public interface IAIConfigurationStore
{
    Task<AIConfigurationSnapshot?> LoadAsync(CancellationToken cancellationToken);
    Task SaveAsync(AIConfigurationSnapshot snapshot, CancellationToken cancellationToken);
}

public interface IAIConfigurationService
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    string? InitializationError { get; }
    long CurrentRevision { get; }
    AIConfigurationSnapshot CurrentSnapshot { get; }
    AIConfigurationPreview PreviewImport(string json);
    Task<AIConfigurationPreview> GeneratePreviewAsync(AIProviderRequest request, CancellationToken cancellationToken);
    Task<long> ApplyAsync(Guid previewToken, CancellationToken cancellationToken = default);
    Task<long> UndoAsync(CancellationToken cancellationToken = default);
}

public sealed class AIConfigurationService(
    IAIConfigurationCodec codec,
    IAIConfigurationRuntime runtime,
    IAIConfigurationStore store,
    IAIProvider provider) : IAIConfigurationService
{
    private readonly SemaphoreSlim _transaction = new(1, 1);
    private readonly object _previewGate = new();
    private readonly Dictionary<Guid, AIConfigurationPreview> _previews = [];
    private AIConfigurationSnapshot _current = new();
    private AIConfigurationSnapshot? _undoSnapshot;
    private long _revision;
    private bool _initialized;
    public string? InitializationError { get; private set; }

    public long CurrentRevision => Interlocked.Read(ref _revision);

    public AIConfigurationSnapshot CurrentSnapshot => CaptureSnapshot();

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _transaction.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized) return;
            var persisted = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (persisted is null)
            {
                // First-run migration captures existing settings after their legacy migrations finish.
                _current = Clone(runtime.Capture());
                await store.SaveAsync(_current, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                ValidateSnapshot(persisted);
                // Existing Sampan settings are the authority because users may have edited them
                // outside this service since the last AI import. Reconcile the AI snapshot after
                // Settings and its legacy EQ migration have completed.
                _current = Clone(runtime.Capture() with
                {
                    DeviceCategory = persisted.DeviceCategory,
                    Explanation = persisted.Explanation,
                    Events = persisted.Events,
                });
                await store.SaveAsync(_current, cancellationToken).ConfigureAwait(false);
            }
            _initialized = true;
            InitializationError = null;
        }
        catch (Exception ex)
        {
            InitializationError = ex.Message;
            throw;
        }
        finally { _transaction.Release(); }
    }

    public AIConfigurationPreview PreviewImport(string json)
    {
        EnsureInitialized();
        var current = CaptureSnapshot();
        var revision = CurrentRevision;
        var preview = codec.PreviewImport(json, current, revision);
        if (runtime.GetApplyBlockReason(current, preview.Candidate) is { } reason)
            preview = preview with { CanApply = false, Warnings = Array.AsReadOnly(preview.Warnings.Append(reason).ToArray()) };
        if (revision != CurrentRevision || !SameRuntimeSnapshot(current, runtime.Capture()))
            throw new InvalidOperationException("The current configuration changed while the preview was being prepared.");
        lock (_previewGate)
        {
            _previews[preview.Id] = preview;
            if (_previews.Count > 16)
            {
                var oldest = _previews.Keys.First();
                _previews.Remove(oldest);
            }
        }
        return FreezePreview(preview);
    }

    public async Task<AIConfigurationPreview> GeneratePreviewAsync(AIProviderRequest request, CancellationToken cancellationToken)
    {
        var json = await provider.GenerateAsync(request, cancellationToken).ConfigureAwait(false);
        return PreviewImport(json);
    }

    public async Task<long> ApplyAsync(Guid previewToken, CancellationToken cancellationToken = default)
    {
        EnsureInitialized();
        await _transaction.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            AIConfigurationPreview preview;
            lock (_previewGate)
            {
                if (!_previews.TryGetValue(previewToken, out preview!))
                    throw new KeyNotFoundException("The preview token is unknown or expired.");
            }
            if (!preview.CanApply)
                throw new NotSupportedException("This validated recommendation cannot be applied until its runtime behavior is supported.");
            if (preview.BaseRevision != _revision || !SameRuntimeSnapshot(preview.Current, runtime.Capture()))
                throw new InvalidOperationException("The preview is stale because the current configuration changed.");

            var previous = CaptureSnapshot();
            var next = Clone(preview.Candidate);
            cancellationToken.ThrowIfCancellationRequested();
            await store.SaveAsync(next, CancellationToken.None).ConfigureAwait(false);
            try
            {
                if (!SameRuntimeSnapshot(previous, runtime.Capture())) throw new AIConfigurationConflictException();
                await runtime.ApplyIfUnchangedAsync(previous, next, CancellationToken.None).ConfigureAwait(false);
            }
            catch (AIConfigurationConflictException conflict)
            {
                try { await RepairPersistenceAsync().ConfigureAwait(false); }
                catch (Exception error) { throw new AggregateException("The configuration changed and persistence repair failed.", conflict, error); }
                throw;
            }
            catch (Exception applyError)
            {
                var rollbackErrors = new List<Exception>();
                try { await runtime.ApplyAsync(previous, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) { rollbackErrors.Add(ex); }
                try { await RepairPersistenceAsync().ConfigureAwait(false); }
                catch (Exception ex) { rollbackErrors.Add(ex); }
                if (rollbackErrors.Count > 0)
                    throw new AggregateException("Applying the configuration failed and one or more rollback steps also failed.", [applyError, .. rollbackErrors]);
                throw;
            }

            _undoSnapshot = previous;
            _current = next;
            Interlocked.Increment(ref _revision);
            lock (_previewGate) _previews.Clear();
            return _revision;
        }
        finally { _transaction.Release(); }
    }

    public async Task<long> UndoAsync(CancellationToken cancellationToken = default)
    {
        EnsureInitialized();
        await _transaction.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previous = _undoSnapshot ?? throw new InvalidOperationException("There is no applied configuration to undo.");
            var current = CaptureSnapshot();
            if (!SameRuntimeSnapshot(_current, current))
            {
                _undoSnapshot = null;
                throw new InvalidOperationException("The configuration changed after the last AI apply; undo is no longer safe.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            await store.SaveAsync(previous, CancellationToken.None).ConfigureAwait(false);
            try
            {
                if (!SameRuntimeSnapshot(current, runtime.Capture())) throw new AIConfigurationConflictException();
                await runtime.ApplyIfUnchangedAsync(current, previous, CancellationToken.None).ConfigureAwait(false);
            }
            catch (AIConfigurationConflictException conflict)
            {
                _undoSnapshot = null;
                try { await RepairPersistenceAsync().ConfigureAwait(false); }
                catch (Exception error) { throw new AggregateException("Undo conflicted and persistence repair failed.", conflict, error); }
                throw;
            }
            catch (Exception applyError)
            {
                var rollbackErrors = new List<Exception>();
                try { await runtime.ApplyAsync(current, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) { rollbackErrors.Add(ex); }
                try { await RepairPersistenceAsync().ConfigureAwait(false); }
                catch (Exception ex) { rollbackErrors.Add(ex); }
                if (rollbackErrors.Count > 0)
                    throw new AggregateException("Undo failed and one or more rollback steps also failed.", [applyError, .. rollbackErrors]);
                throw;
            }
            _undoSnapshot = null;
            _current = Clone(previous);
            Interlocked.Increment(ref _revision);
            lock (_previewGate) _previews.Clear();
            return _revision;
        }
        finally { _transaction.Release(); }
    }

    private void EnsureInitialized()
    {
        if (!_initialized) throw new InvalidOperationException(InitializationError ?? "AI configuration service has not completed startup migration.");
    }

    private async Task RepairPersistenceAsync()
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var actual = CaptureSnapshot();
            await store.SaveAsync(actual, CancellationToken.None).ConfigureAwait(false);
            if (SameRuntimeSnapshot(actual, runtime.Capture())) return;
        }
        throw new AIConfigurationConflictException();
    }

    private static AIConfigurationPreview FreezePreview(AIConfigurationPreview preview) => preview with
    {
        Current = Clone(preview.Current),
        Candidate = Clone(preview.Candidate),
        Changes = Array.AsReadOnly(preview.Changes.ToArray()),
        Warnings = Array.AsReadOnly(preview.Warnings.ToArray()),
    };

    private AIConfigurationSnapshot CaptureSnapshot() => Clone(runtime.Capture() with
    {
        DeviceCategory = _current.DeviceCategory,
        Explanation = _current.Explanation,
        Events = _current.Events,
    });

    private static AIConfigurationSnapshot Clone(AIConfigurationSnapshot value) => value with
    {
        BandsDb = Array.AsReadOnly(value.BandsDb.ToArray()),
        Events = value.Events is null ? null : Array.AsReadOnly(value.Events.Select(item => item with { }).ToArray()),
    };

    private static void ValidateSnapshot(AIConfigurationSnapshot snapshot)
    {
        var invalid = snapshot.BandsDb is null || !double.IsFinite(snapshot.TargetLufs) || snapshot.TargetLufs is < -30 or > -5
            || !double.IsFinite(snapshot.TempoRatio) || snapshot.TempoRatio is < 0.25 or > 2
            || !double.IsFinite(snapshot.PitchSemitones) || snapshot.PitchSemitones is < -6 or > 6
            || snapshot.ReverbMixPercent is < 0 or > 60
            || !double.IsFinite(snapshot.PreampDb) || snapshot.PreampDb is < -24 or > 0
            || snapshot.BandsDb.Count != 10 || snapshot.BandsDb.Any(value => !double.IsFinite(value) || value is < -12 or > 12)
            || snapshot.ReverbMixPercent is < 0 or > 60
            || snapshot.PreampDb is < -24 or > 0
            || snapshot.Explanation is { } explanation && (explanation.Length > 2000 || explanation.Any(char.IsControl))
            || snapshot.Events is { } events && (events.Count is < 1 or > 64 || events.Any(item => item is null));
        if (invalid) throw new InvalidDataException("Persisted AI configuration is outside supported limits.");
        if (snapshot.DeviceCategory is not null and not ("headphones" or "speakers" or "car" or "other"))
            throw new InvalidDataException("Persisted device category is unknown.");
        if (snapshot.Events is { } plan)
        {
            var previous = -1d;
            foreach (var item in plan)
            {
                var validValue = item.Operation switch
                {
                    "setTempoRatio" => item.BandIndex is null && double.IsFinite(item.Value) && item.Value is >= 0.25 and <= 2,
                    "setPitchSemitones" => item.BandIndex is null && double.IsFinite(item.Value) && item.Value is >= -6 and <= 6,
                    "setReverbMixPercent" => item.BandIndex is null && item.Value is >= 0 and <= 60 && item.Value == Math.Truncate(item.Value),
                    "setEqBandDb" => item.BandIndex is >= 0 and < 10 && double.IsFinite(item.Value) && item.Value is >= -12 and <= 12,
                    _ => false,
                };
                if (!double.IsFinite(item.AtSeconds) || item.AtSeconds is < 0 or > 14400 || item.AtSeconds - previous < 0.25 || !validValue)
                    throw new InvalidDataException("Persisted DJ plan contains an invalid event.");
                previous = item.AtSeconds;
            }
        }
    }

    public static bool SameRuntimeSnapshot(AIConfigurationSnapshot left, AIConfigurationSnapshot right) =>
        left.NormalizationEnabled == right.NormalizationEnabled
        && left.TargetLufs == right.TargetLufs
        && left.TempoRatio == right.TempoRatio
        && left.PitchSemitones == right.PitchSemitones
        && left.ReverbMixPercent == right.ReverbMixPercent
        && left.EqualizerEnabled == right.EqualizerEnabled
        && left.PreampDb == right.PreampDb
        && left.AutoHeadroom == right.AutoHeadroom
        && left.BandsDb.SequenceEqual(right.BandsDb)
        && left.ExclusiveMode == right.ExclusiveMode;
}
