namespace UntamedMusicPlayer.Playback;

public sealed partial class MusicPlayer
{
    /// <summary>Waits for the verified native result. Caller must keep output paused or stopped.</summary>
    public Task<bool> ApplyAIEqualizer10Async(ReadOnlyMemory<double> bandsDb, bool enabled, double preampDb, bool automaticHeadroom) =>
        _audioEngine.ApplyEqualizer10Async(bandsDb, enabled, preampDb, automaticHeadroom);
}
