using Microsoft.UI.Dispatching;
using UntamedMusicPlayer.Models;
using UntamedMusicPlayer.Playback;
using Windows.Media.Playback;

namespace UntamedMusicPlayer.AIConfiguration;

public sealed class SampanAIConfigurationRuntime : IAIConfigurationRuntime
{
    public AIConfigurationSnapshot Capture() => new()
    {
        DeviceCategory = null,
        NormalizationEnabled = Settings.IsLoudnessNormalizationEnabled,
        TargetLufs = Settings.LoudnessTargetLufs,
        TempoRatio = Data.PlayState.Speed,
        PitchSemitones = Data.PlayState.PitchSemitones,
        ReverbMixPercent = Settings.ReverbMixPercent,
        EqualizerEnabled = Settings.IsEqualizerOn,
        PreampDb = Settings.EqualizerPreampDb,
        AutoHeadroom = Settings.EqualizerAutoHeadroom,
        BandsDb = Array.AsReadOnly(Settings.EqualizerBands.ToArray()),
        ExclusiveMode = Data.PlayState.IsExclusiveMode,
    };

    public string? GetApplyBlockReason(AIConfigurationSnapshot current, AIConfigurationSnapshot candidate)
    {
        if (current.ExclusiveMode != candidate.ExclusiveMode)
            return "AI recommendations cannot change the output device routing mode.";
        if (current.TempoRatio != candidate.TempoRatio || current.PitchSemitones != candidate.PitchSemitones
            || current.ReverbMixPercent != candidate.ReverbMixPercent
            || current.NormalizationEnabled != candidate.NormalizationEnabled
            || current.NormalizationEnabled && current.TargetLufs != candidate.TargetLufs)
            return "Applying tempo, pitch, reverb or active normalization awaits an observable native result.";
        if (EqualizerChanged(current, candidate) && Data.PlayState.PlayState == MediaPlaybackState.Playing)
            return "Pause playback, then create a new preview to apply or undo EQ. Live EQ changes are not supported.";
        return null;
    }

    public Task ApplyAsync(AIConfigurationSnapshot snapshot, CancellationToken cancellationToken) =>
        ApplyIfUnchangedAsync(Capture(), snapshot, cancellationToken);

    public Task ApplyIfUnchangedAsync(AIConfigurationSnapshot expected, AIConfigurationSnapshot candidate, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return OnUiThreadAsync(async () =>
        {
            if (!AIConfigurationService.SameRuntimeSnapshot(expected, Capture()))
                throw new AIConfigurationConflictException();
            if (GetApplyBlockReason(expected, candidate) is { } reason) throw new NotSupportedException(reason);
            var preparedBands = candidate.BandsDb.ToArray();
            // The physical-output guard is enforced again by native code on the playback queue.
            if (EqualizerChanged(expected, candidate))
            {
                if (!await Data.MusicPlayer.ApplyAIEqualizer10Async(preparedBands, candidate.EqualizerEnabled, candidate.PreampDb, candidate.AutoHeadroom))
                {
                    if (!AIConfigurationService.SameRuntimeSnapshot(expected, Capture()))
                        throw new AIConfigurationConflictException();
                    throw new InvalidOperationException("EQ was rejected by the playback engine. Keep playback paused; the prior native EQ configuration was retained.");
                }
                if (!AIConfigurationService.SameRuntimeSnapshot(expected, Capture()))
                {
                    // The user may edit settings while the playback queue is awaited.
                    // Preserve that edit in both settings and native EQ, rather than publishing the candidate.
                    Exception? restorationError = null;
                    try
                    {
                        var restored = false;
                        for (var attempt = 0; attempt < 4; attempt++)
                        {
                            var actual = Capture();
                            if (!await ApplyEqualizerAsync(actual)) break;
                            if (AIConfigurationService.SameRuntimeSnapshot(actual, Capture()))
                            {
                                restored = true;
                                break;
                            }
                        }
                        if (!restored)
                            restorationError = new InvalidOperationException("The concurrent EQ edit could not be restored; pause playback before retrying.");
                    }
                    catch (Exception ex) { restorationError = ex; }
                    throw new AIConfigurationConflictException(restorationError);
                }
            }
            // Synchronous UI commit: no dispatcher yield, individual writes or native calls.
            // The store has already atomically committed the complete legacy/AI key set.
            Settings.ApplyAIConfigurationValues(candidate, preparedBands);
        });
    }

    private static bool EqualizerChanged(AIConfigurationSnapshot current, AIConfigurationSnapshot candidate) =>
        current.EqualizerEnabled != candidate.EqualizerEnabled || current.PreampDb != candidate.PreampDb
        || current.AutoHeadroom != candidate.AutoHeadroom || !current.BandsDb.SequenceEqual(candidate.BandsDb);

    private static Task<bool> ApplyEqualizerAsync(AIConfigurationSnapshot snapshot) =>
        Data.MusicPlayer.ApplyAIEqualizer10Async(snapshot.BandsDb.ToArray(), snapshot.EqualizerEnabled, snapshot.PreampDb, snapshot.AutoHeadroom);

    internal static Task OnUiThreadAsync(Func<Task> action)
    {
        var dispatcher = App.MainWindow?.DispatcherQueue;
        if (dispatcher is null)
            throw new InvalidOperationException("Playback settings require the live UI dispatcher.");
        if (dispatcher.HasThreadAccess) return action();

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcher.TryEnqueue(DispatcherQueuePriority.Normal, async () =>
        {
            try { await action(); completion.TrySetResult(); }
            catch (Exception ex) { completion.TrySetException(ex); }
        }))
            completion.TrySetException(new InvalidOperationException("The UI dispatcher is shutting down."));
        return completion.Task;
    }
}
