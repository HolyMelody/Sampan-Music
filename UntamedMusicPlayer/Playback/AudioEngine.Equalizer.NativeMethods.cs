using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace UntamedMusicPlayer.Playback;

public sealed partial class AudioEngine
{
    private static partial class NativeMethods
    {
        [LibraryImport(NativeLibraryName, EntryPoint = "BaeSetParametricEqualizer")]
        [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvStdcall) })]
        internal static unsafe partial int SetParametricEqualizer(
            int isOn, EqualizerFilter* filters, uint count, double preampDb, int automaticHeadroom);

        [LibraryImport(NativeLibraryName, EntryPoint = "BaeGetEqualizerResponse")]
        [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvStdcall) })]
        internal static unsafe partial int GetEqualizerResponse(
            EqualizerFilter* filters, uint count, double sampleRate, double* frequenciesHz, double* responseDb, uint frequencyCount);

        [LibraryImport(NativeLibraryName, EntryPoint = "BaeEstimateEqualizerPeak")]
        [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvStdcall) })]
        internal static unsafe partial int EstimateEqualizerPeak(
            EqualizerFilter* filters, uint count, double sampleRate, double sourcePeakDbfs,
            double preampDb, int automaticHeadroom, double* estimatedPeakDbfs);
    }
}
