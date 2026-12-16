namespace UntamedMusicPlayer.Playback;

public sealed partial class AudioEngine
{
    private static readonly double[] Equalizer10CentersHz =
        [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];

    /// <summary>
    /// Applies the legacy ten-band configuration on the playback queue and waits
    /// for the native result. Pause or stop output before applying; native code
    /// rejects active output and preserves the prior configuration on failure.
    /// </summary>
    public Task<bool> ApplyEqualizer10Async(
        ReadOnlyMemory<double> bandsDb,
        bool enabled = true,
        double preampDb = 0.0,
        bool automaticHeadroom = true,
        double sampleRate = 48000.0)
    {
        if (bandsDb.Length != Equalizer10CentersHz.Length || !double.IsFinite(sampleRate) || sampleRate <= 0.0)
            return Task.FromResult(false);

        double[] gains = bandsDb.ToArray();
        var filters = new EqualizerFilter[gains.Length];
        for (int i = 0; i < gains.Length; i++)
        {
            if (!double.IsFinite(gains[i]) || gains[i] < -12.0 || gains[i] > 12.0 ||
                Equalizer10CentersHz[i] >= sampleRate * 0.5)
                return Task.FromResult(false);
            filters[i] = new EqualizerFilter(EqualizerFilterType.Peaking, Equalizer10CentersHz[i], gains[i]);
        }

        if (!double.IsFinite(preampDb) || preampDb < -24.0 || preampDb > 0.0)
            return Task.FromResult(false);

        return ExecuteOnPlaybackThreadAsync(() =>
            SetParametricEqualizer(filters, sampleRate, enabled, preampDb, automaticHeadroom));
    }
}
