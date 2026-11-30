namespace Tars.Voice.Dsp;

internal interface IAudioPreprocessor : IDisposable
{
    /// <summary>Processa PCM 16-bit mono in-place na taxa informada (pipeline Tars: 16 kHz).</summary>
    void Process(Span<short> pcm, int sampleRate);

    /// <summary>Aplica só o high-pass (para medição na calibração, sem gate).</summary>
    void ProcessHighPassOnly(Span<short> pcm, int sampleRate);

    void ApplyGateThresholds(float open, float close);

    float GateOpen { get; }
    float GateClose { get; }
    bool RnnoiseActive { get; }
}
