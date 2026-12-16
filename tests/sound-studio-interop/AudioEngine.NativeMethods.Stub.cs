using System.Runtime.InteropServices;

namespace UntamedMusicPlayer.Playback;

public sealed partial class AudioEngine
{
    private const string NativeLibraryName = "BassAudioEngine.dll";

    private static partial class NativeMethods
    {
    }
}
