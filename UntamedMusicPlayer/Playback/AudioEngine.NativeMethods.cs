using System.Runtime.InteropServices;

namespace UntamedMusicPlayer.Playback;

public sealed partial class AudioEngine
{
    private const string NativeLibraryName = "BassAudioEngine.dll";

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void NativePlaybackCallback();

    private static partial class NativeMethods
    {
        [LibraryImport(NativeLibraryName, EntryPoint = "BaeSetCallbacks")]
        internal static partial void SetCallbacks(
            NativePlaybackCallback? playbackEndedCallback,
            NativePlaybackCallback? playbackFailedCallback
        );

        [LibraryImport(NativeLibraryName, EntryPoint = "BaeInitialize")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool Initialize();

        [LibraryImport(NativeLibraryName, EntryPoint = "BaeShutdown")]
        internal static partial void Shutdown();

        [LibraryImport(
            NativeLibraryName,
            EntryPoint = "BaeLoadSong",
            StringMarshalling = StringMarshalling.Utf16
        )]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool LoadSong(
            string path,
            [MarshalAs(UnmanagedType.Bool)] bool isOnline,
            [MarshalAs(UnmanagedType.Bool)] bool isExclusiveMode,
            double volume,
            double speed,
            out double totalSeconds
        );

        [LibraryImport(NativeLibraryName, EntryPoint = "BaeStop")]
        internal static partial void Stop();

        [LibraryImport(NativeLibraryName, EntryPoint = "BaePlay")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool Play([MarshalAs(UnmanagedType.Bool)] bool isExclusiveMode);

        [LibraryImport(NativeLibraryName, EntryPoint = "BaePause")]
        internal static partial void Pause([MarshalAs(UnmanagedType.Bool)] bool isExclusiveMode);

        [LibraryImport(NativeLibraryName, EntryPoint = "BaeSetSpeed")]
        internal static partial void SetSpeed(double speed);

        [LibraryImport(NativeLibraryName, EntryPoint = "BaeSetPitch")]
        internal static partial void SetPitch(double semitones);

        [LibraryImport(NativeLibraryName, EntryPoint = "BaeSetSoundField")]
        internal static partial void SetSoundField(double wetMix);

        [LibraryImport(NativeLibraryName, EntryPoint = "BaeSetVolume")]
        internal static partial void SetVolume(double volume);

        [LibraryImport(NativeLibraryName, EntryPoint = "BaeGetPositionSeconds")]
        internal static partial double GetPositionSeconds();

        [LibraryImport(NativeLibraryName, EntryPoint = "BaeSetPositionSeconds")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool SetPositionSeconds(double targetSeconds);

        [LibraryImport(NativeLibraryName, EntryPoint = "BaeGetLastError")]
        internal static partial int GetLastError();

        [LibraryImport(NativeLibraryName, EntryPoint = "BaeIsLastErrorBusy")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool IsLastErrorBusy();

        [DllImport(NativeLibraryName, EntryPoint = "BaeSetEqualizer")]
        internal static extern void SetEqualizer(
            int isOn,
            double band1,
            double band2,
            double band3,
            double band4,
            double band5
        );

        [DllImport(NativeLibraryName, EntryPoint = "BaeSetEqualizer10Ex")]
        internal static extern void SetEqualizerEx(
            int isOn, double band1, double band2, double band3, double band4, double band5,
            double band6, double band7, double band8, double band9, double band10,
            double preampDb, int automaticHeadroom);

        [LibraryImport(NativeLibraryName, EntryPoint = "BaePreloadSong", StringMarshalling = StringMarshalling.Utf16)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool PreloadSong(string path, [MarshalAs(UnmanagedType.Bool)] bool isOnline, [MarshalAs(UnmanagedType.Bool)] bool isExclusiveMode, double volume, double speed, long transitionId, double boundaryGapSeconds, double gainDb, out double totalSeconds);

        [LibraryImport(NativeLibraryName, EntryPoint = "BaeSetPreloadGeneration")]
        internal static partial void SetPreloadGeneration(long transitionId);

        [LibraryImport(NativeLibraryName, EntryPoint = "BaeConsumePreloadedTransition")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool ConsumePreloadedTransition(out long transitionId, out double totalSeconds, out double gapMilliseconds);

        [LibraryImport(NativeLibraryName, EntryPoint = "BaeCancelPreload")]
        internal static partial void CancelPreload();

        [LibraryImport(NativeLibraryName, EntryPoint = "BaeLoudnessOpen", StringMarshalling = StringMarshalling.Utf16)]
        internal static partial nint LoudnessOpen(string path);
        [LibraryImport(NativeLibraryName, EntryPoint = "BaeLoudnessRead")]
        internal static partial int LoudnessRead(nint context);
        [LibraryImport(NativeLibraryName, EntryPoint = "BaeLoudnessResult")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool LoudnessResult(nint context, out double integratedLufs, out double peakDbfs);
        [LibraryImport(NativeLibraryName, EntryPoint = "BaeLoudnessClose")]
        internal static partial void LoudnessClose(nint context);
        [LibraryImport(NativeLibraryName, EntryPoint = "BaeSetNormalizationGain")]
        internal static partial void SetNormalizationGain(double gainDb);
    }
}
