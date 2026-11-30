using System.Runtime.InteropServices;

namespace Tars.Voice.Dsp;

internal static class RnnoiseNative
{
    private const string Dll = "rnnoise";

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr rnnoise_create(IntPtr model);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void rnnoise_destroy(IntPtr state);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int rnnoise_get_frame_size();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern float rnnoise_process_frame(IntPtr state, float[] output, float[] input);
}
