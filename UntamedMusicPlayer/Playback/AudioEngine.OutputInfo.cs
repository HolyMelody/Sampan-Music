using System.Runtime.InteropServices;
using System.Text;
using ZLogger;

namespace UntamedMusicPlayer.Playback;

public sealed partial class AudioEngine
{
    private void LogOutputInfo()
    {
        var output = new StringBuilder(1024);
        if (NativeMethods.GetOutputInfo(output, (uint)output.Capacity))
            _logger.ZLogInformation($"实际输出格式: {output.ToString()}");
    }

    private static partial class NativeMethods
    {
        [DllImport(NativeLibraryName, EntryPoint = "BaeGetOutputInfo", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetOutputInfo(StringBuilder text, uint capacity);
    }
}
