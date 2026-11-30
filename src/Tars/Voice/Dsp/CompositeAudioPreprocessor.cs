namespace Tars.Voice.Dsp;

internal sealed class CompositeAudioPreprocessor : IAudioPreprocessor
{
    private readonly HighPassGatePreprocessor _stage1;
    private readonly RnnoisePreprocessor? _rnnoise;
    private bool _disposed;

    public CompositeAudioPreprocessor(HighPassGatePreprocessor stage1, RnnoisePreprocessor? rnnoise)
    {
        _stage1 = stage1;
        _rnnoise = rnnoise;
    }

    public float GateOpen => _stage1.GateOpen;
    public float GateClose => _stage1.GateClose;
    public bool RnnoiseActive => _rnnoise is not null;

    public void ApplyGateThresholds(float open, float close) =>
        _stage1.ApplyGateThresholds(open, close);

    public void Process(Span<short> pcm, int sampleRate)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _stage1.Process(pcm, sampleRate, applyGate: true);
        if (sampleRate == 16000)
            _rnnoise?.Process(pcm);
    }

    public void ProcessHighPassOnly(Span<short> pcm, int sampleRate)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _stage1.Process(pcm, sampleRate, applyGate: false);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _rnnoise?.Dispose();
        _stage1.Dispose();
    }
}
