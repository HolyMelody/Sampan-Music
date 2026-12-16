using System.Runtime.InteropServices;
using UntamedMusicPlayer.Playback;

static void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name);
}

Check(Marshal.SizeOf<EqualizerFilter>() == 40, "managed BaeEqFilter size is 40 bytes");
Check(Marshal.OffsetOf<EqualizerFilter>(nameof(EqualizerFilter.Type)).ToInt32() == 0, "type offset is 0");
Check(Marshal.OffsetOf<EqualizerFilter>(nameof(EqualizerFilter.FrequencyHz)).ToInt32() == 8, "frequency offset is 8");
Check(Marshal.OffsetOf<EqualizerFilter>(nameof(EqualizerFilter.GainDb)).ToInt32() == 16, "gain offset is 16");
Check(Marshal.OffsetOf<EqualizerFilter>(nameof(EqualizerFilter.Q)).ToInt32() == 24, "Q offset is 24");
Check(Marshal.OffsetOf<EqualizerFilter>(nameof(EqualizerFilter.ShelfSlope)).ToInt32() == 32, "shelf slope offset is 32");

EqualizerFilter filter = new(EqualizerFilterType.Peaking, 1000.0, 6.0, 0.7071067811865476, 1.0);
double[] frequencies = [1000.0, 2000.0];
double[] response = new double[2];
Check(AudioEngine.GetEqualizerResponse([filter], 44100.0, frequencies, response), "managed response call succeeds");
Check(Math.Abs(response[0] - 6.0) < 0.05 && response[1] < response[0], "native parsed asymmetric filter fields and returned matching response");
Check(AudioEngine.EstimateEqualizerPeak([filter], 44100.0, -0.2, 0.0, false, out double peak) &&
    Math.Abs(peak - 5.8) < 1e-9, "managed peak estimate call succeeds");
Check(AudioEngine.SetParametricEqualizer([filter], 44100.0), "managed setter reaches native ABI successfully");
EqualizerFilter invalid = new(EqualizerFilterType.Peaking, 22050.0, 6.0);
Check(!AudioEngine.SetParametricEqualizer([invalid], 44100.0), "managed preflight rejects Nyquist frequency");
EqualizerFilter[] pair = [new(EqualizerFilterType.LowShelf, 200, 4, 0.7, 0.4),
    new(EqualizerFilterType.HighShelf, 4000, -3, 0.9, 0.8)];
double[] first = new double[2], second = new double[2], combined = new double[2];
Check(AudioEngine.GetEqualizerResponse(pair.AsSpan(0, 1), 44100, frequencies, first) &&
    AudioEngine.GetEqualizerResponse(pair.AsSpan(1, 1), 44100, frequencies, second) &&
    AudioEngine.GetEqualizerResponse(pair, 44100, frequencies, combined) &&
    Math.Abs(combined[0] - first[0] - second[0]) < 1e-9 &&
    Math.Abs(combined[1] - first[1] - second[1]) < 1e-9,
    "native parses two asymmetric array entries with 40-byte stride");
Console.WriteLine("TOTAL 12 passed");
