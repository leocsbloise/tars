namespace Tars.Voice.Dsp;

/// <summary>
/// RNNoise via DLL nativa: 16 kHz PCM → 48 kHz (×3) → frames → de volta a 16 kHz.
/// Processa blocos completos de frame; o restante do buffer permanece (já passou pelo stage 1).
/// </summary>
internal sealed class RnnoisePreprocessor : IDisposable
{
    private readonly IntPtr _state;
    private readonly int _frame48;
    private readonly int _frame16;
    private readonly float[] _in48;
    private readonly float[] _out48;
    private readonly short[] _frame16Buf;
    private bool _disposed;

    private RnnoisePreprocessor(IntPtr state, int frame48)
    {
        _state = state;
        _frame48 = frame48;
        _frame16 = Math.Max(1, frame48 / 3);
        _in48 = new float[frame48];
        _out48 = new float[frame48];
        _frame16Buf = new short[_frame16];
    }

    public static RnnoisePreprocessor? TryCreate()
    {
        try
        {
            var state = RnnoiseNative.rnnoise_create(IntPtr.Zero);
            if (state == IntPtr.Zero)
                return null;

            var frame = RnnoiseNative.rnnoise_get_frame_size();
            if (frame <= 0)
                frame = 480;

            return new RnnoisePreprocessor(state, frame);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"RNNoise indisponivel ({ex.GetType().Name}): {ex.Message}");
            return null;
        }
    }

    public void Process(Span<short> pcm16k)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (pcm16k.IsEmpty)
            return;

        for (var i = 0; i + _frame16 <= pcm16k.Length; i += _frame16)
        {
            var slice = pcm16k.Slice(i, _frame16);
            slice.CopyTo(_frame16Buf);
            Upsample3(_frame16Buf, _in48);
            RnnoiseNative.rnnoise_process_frame(_state, _out48, _in48);
            Downsample3To(_out48, slice);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_state != IntPtr.Zero)
            RnnoiseNative.rnnoise_destroy(_state);
    }

    private static void Upsample3(ReadOnlySpan<short> input16, Span<float> output48)
    {
        for (var i = 0; i < input16.Length; i++)
        {
            var a = (float)input16[i];
            var b = i + 1 < input16.Length ? input16[i + 1] : input16[i];
            var o = i * 3;
            output48[o] = a;
            output48[o + 1] = a + (b - a) * (1f / 3f);
            output48[o + 2] = a + (b - a) * (2f / 3f);
        }
    }

    private static void Downsample3To(ReadOnlySpan<float> input48, Span<short> output16)
    {
        for (var i = 0; i < output16.Length; i++)
        {
            var o = i * 3;
            var avg = (input48[o] + input48[o + 1] + input48[o + 2]) / 3f;
            output16[i] = (short)Math.Clamp((int)MathF.Round(avg), short.MinValue, short.MaxValue);
        }
    }
}
