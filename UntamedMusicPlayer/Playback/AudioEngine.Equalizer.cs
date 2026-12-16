using System.Runtime.InteropServices;

namespace UntamedMusicPlayer.Playback;

public enum EqualizerFilterType : int
{
    Peaking = 0,
    LowShelf = 1,
    HighShelf = 2,
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public readonly struct EqualizerFilter
{
    public readonly EqualizerFilterType Type;
    public readonly double FrequencyHz;
    public readonly double GainDb;
    public readonly double Q;
    public readonly double ShelfSlope;

    static EqualizerFilter()
    {
        if (Marshal.SizeOf<EqualizerFilter>() != 40 ||
            Marshal.OffsetOf<EqualizerFilter>(nameof(Type)).ToInt32() != 0 ||
            Marshal.OffsetOf<EqualizerFilter>(nameof(FrequencyHz)).ToInt32() != 8 ||
            Marshal.OffsetOf<EqualizerFilter>(nameof(GainDb)).ToInt32() != 16 ||
            Marshal.OffsetOf<EqualizerFilter>(nameof(Q)).ToInt32() != 24 ||
            Marshal.OffsetOf<EqualizerFilter>(nameof(ShelfSlope)).ToInt32() != 32)
            throw new TypeLoadException("EqualizerFilter does not match the native BaeEqFilter ABI.");
    }

    public EqualizerFilter(
        EqualizerFilterType type,
        double frequencyHz,
        double gainDb,
        double q = 0.7071067811865476,
        double shelfSlope = 1.0)
    {
        Type = type;
        FrequencyHz = frequencyHz;
        GainDb = gainDb;
        Q = q;
        ShelfSlope = shelfSlope;
    }
}

public sealed partial class AudioEngine
{
    private const int MaximumParametricFilters = 10;
    private const double MinimumEqFrequencyHz = 20.0;
    private const double MinimumEqGainDb = -12.0;
    private const double MaximumEqGainDb = 12.0;
    private const double MinimumEqQ = 0.25;
    private const double MaximumEqQ = 10.0;
    private const double MinimumEqShelfSlope = 0.1;
    private const double MaximumEqShelfSlope = 1.0;

    /// <summary>
    /// Applies a validated filter set to the native playback chain. The supplied
    /// sample rate is used for managed preflight; native code validates the actual
    /// active stream rate again. False means the values were rejected or native
    /// effect installation failed and the previous native configuration remains.
    /// Pause or stop output before calling; active output is rejected. This is
    /// a synchronous low-level call and must not run in an audio callback.
    /// </summary>
    public static unsafe bool SetParametricEqualizer(
        ReadOnlySpan<EqualizerFilter> filters,
        double sampleRate,
        bool enabled = true,
        double preampDb = 0.0,
        bool automaticHeadroom = true)
    {
        if (!ValidateFilters(filters, sampleRate) || !IsValidPreamp(preampDb))
            return false;

        fixed (EqualizerFilter* filterPointer = filters)
        {
            return NativeMethods.SetParametricEqualizer(
                enabled ? 1 : 0,
                filterPointer,
                (uint)filters.Length,
                preampDb,
                automaticHeadroom ? 1 : 0) != 0;
        }
    }

    /// <summary>Returns the combined magnitude response in dB for each frequency.</summary>
    public static unsafe bool GetEqualizerResponse(
        ReadOnlySpan<EqualizerFilter> filters,
        double sampleRate,
        ReadOnlySpan<double> frequenciesHz,
        Span<double> responseDb)
    {
        if (!ValidateFilters(filters, sampleRate) || responseDb.Length != frequenciesHz.Length)
            return false;
        for (int i = 0; i < frequenciesHz.Length; i++)
        {
            if (!double.IsFinite(frequenciesHz[i]) || frequenciesHz[i] <= 0.0 ||
                frequenciesHz[i] >= sampleRate * 0.5)
                return false;
        }

        fixed (EqualizerFilter* filterPointer = filters)
        fixed (double* frequencyPointer = frequenciesHz)
        fixed (double* responsePointer = responseDb)
        {
            return NativeMethods.GetEqualizerResponse(
                filterPointer,
                (uint)filters.Length,
                sampleRate,
                frequencyPointer,
                responsePointer,
                (uint)frequenciesHz.Length) != 0;
        }
    }

    /// <summary>
    /// Estimates the peak hint using summed positive filter gain. This is not a
    /// hard limiter or a true-peak guarantee.
    /// </summary>
    public static unsafe bool EstimateEqualizerPeak(
        ReadOnlySpan<EqualizerFilter> filters,
        double sampleRate,
        double sourcePeakDbfs,
        double preampDb,
        bool automaticHeadroom,
        out double estimatedPeakDbfs)
    {
        estimatedPeakDbfs = 0.0;
        if (!ValidateFilters(filters, sampleRate) || !IsValidPreamp(preampDb) ||
            !double.IsFinite(sourcePeakDbfs) || sourcePeakDbfs < -120.0 || sourcePeakDbfs > 24.0)
            return false;

        double result;
        fixed (EqualizerFilter* filterPointer = filters)
        {
            bool success = NativeMethods.EstimateEqualizerPeak(
                filterPointer,
                (uint)filters.Length,
                sampleRate,
                sourcePeakDbfs,
                preampDb,
                automaticHeadroom ? 1 : 0,
                &result) != 0;
            if (success) estimatedPeakDbfs = result;
            return success;
        }
    }

    private static bool IsValidPreamp(double preampDb) =>
        double.IsFinite(preampDb) && preampDb >= -24.0 && preampDb <= 0.0;

    private static bool ValidateFilters(ReadOnlySpan<EqualizerFilter> filters, double sampleRate)
    {
        if (filters.Length > MaximumParametricFilters || !double.IsFinite(sampleRate) || sampleRate <= 0.0)
            return false;

        foreach (ref readonly EqualizerFilter filter in filters)
        {
            if (!double.IsFinite(filter.FrequencyHz) || filter.FrequencyHz < MinimumEqFrequencyHz ||
                filter.FrequencyHz >= sampleRate * 0.5 || !double.IsFinite(filter.GainDb) ||
                filter.GainDb < MinimumEqGainDb || filter.GainDb > MaximumEqGainDb)
                return false;

            switch (filter.Type)
            {
                case EqualizerFilterType.Peaking:
                    if (!double.IsFinite(filter.Q) || filter.Q < MinimumEqQ || filter.Q > MaximumEqQ)
                        return false;
                    double bandwidth = (2.0 / Math.Log(2.0)) *
                        Math.Asinh(1.0 / (2.0 * filter.Q)) *
                        Math.Sin(2.0 * Math.PI * filter.FrequencyHz / sampleRate) /
                        (2.0 * Math.PI * filter.FrequencyHz / sampleRate);
                    if (!double.IsFinite(bandwidth) || bandwidth < 0.1 || bandwidth >= 9.9)
                        return false;
                    break;

                case EqualizerFilterType.LowShelf:
                case EqualizerFilterType.HighShelf:
                    if (!double.IsFinite(filter.ShelfSlope) || filter.ShelfSlope < MinimumEqShelfSlope ||
                        filter.ShelfSlope > MaximumEqShelfSlope)
                        return false;
                    break;

                default:
                    return false;
            }
        }
        return true;
    }
}
