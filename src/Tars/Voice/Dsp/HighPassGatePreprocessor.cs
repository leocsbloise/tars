using System.Diagnostics;

namespace Tars.Voice.Dsp;

/// <summary>High-pass de 1 polo + noise gate com histerese e fade.</summary>
internal sealed class HighPassGatePreprocessor : IDisposable
{
    private readonly float _highPassHz;
    private float _gateOpen;
    private float _gateClose;
    private readonly int _holdMs;

    private float _hpPrevX;
    private float _hpPrevY;
    private float _hpAlpha = float.NaN;
    private int _hpRate;

    private bool _gateOpenState;
    private float _gateGain = 1f;
    private long _belowSinceTicks = -1;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public HighPassGatePreprocessor(
        float highPassHz = 90f,
        float gateOpen = 0.08f,
        float gateClose = 0.04f,
        int holdMs = 100)
    {
        _highPassHz = Math.Clamp(highPassHz, 40f, 300f);
        _gateOpen = Math.Clamp(gateOpen, 0.01f, 0.9f);
        _gateClose = Math.Clamp(gateClose, 0.005f, _gateOpen);
        _holdMs = Math.Clamp(holdMs, 20, 500);
    }

    public float GateOpen => _gateOpen;
    public float GateClose => _gateClose;

    public void ApplyGateThresholds(float open, float close)
    {
        _gateOpen = Math.Clamp(open, 0.01f, 0.9f);
        _gateClose = Math.Clamp(close, 0.005f, _gateOpen);
    }

    public void Process(Span<short> pcm, int sampleRate, bool applyGate)
    {
        if (pcm.IsEmpty || sampleRate < 8000)
            return;

        EnsureHighPass(sampleRate);
        ApplyHighPass(pcm);

        if (applyGate)
            ApplyGate(pcm, sampleRate);
    }

    public void Dispose()
    {
    }

    private void EnsureHighPass(int sampleRate)
    {
        if (_hpRate == sampleRate && !float.IsNaN(_hpAlpha))
            return;

        _hpRate = sampleRate;
        // y[n] = α (y[n-1] + x[n] - x[n-1])
        var dt = 1f / sampleRate;
        var rc = 1f / (2f * MathF.PI * _highPassHz);
        _hpAlpha = rc / (rc + dt);
        _hpPrevX = 0;
        _hpPrevY = 0;
    }

    private void ApplyHighPass(Span<short> pcm)
    {
        var alpha = _hpAlpha;
        var prevX = _hpPrevX;
        var prevY = _hpPrevY;

        for (var i = 0; i < pcm.Length; i++)
        {
            var x = pcm[i];
            var y = alpha * (prevY + x - prevX);
            prevX = x;
            prevY = y;
            pcm[i] = (short)Math.Clamp((int)MathF.Round(y), short.MinValue, short.MaxValue);
        }

        _hpPrevX = prevX;
        _hpPrevY = prevY;
    }

    private void ApplyGate(Span<short> pcm, int sampleRate)
    {
        var level = LevelOf(pcm);
        var now = _clock.ElapsedMilliseconds;

        if (_gateOpenState)
        {
            if (level >= _gateClose)
            {
                _belowSinceTicks = -1;
            }
            else if (_belowSinceTicks < 0)
            {
                _belowSinceTicks = now;
            }
            else if (now - _belowSinceTicks >= _holdMs)
            {
                _gateOpenState = false;
                _belowSinceTicks = -1;
            }
        }
        else if (level >= _gateOpen)
        {
            _gateOpenState = true;
            _belowSinceTicks = -1;
        }

        var target = _gateOpenState ? 1f : 0f;
        // ~5 ms attack/release
        var coeff = 1f - MathF.Exp(-1f / Math.Max(1f, sampleRate * 0.005f));
        for (var i = 0; i < pcm.Length; i++)
        {
            _gateGain += (target - _gateGain) * coeff;
            if (_gateGain < 0.002f)
            {
                pcm[i] = 0;
                continue;
            }

            pcm[i] = (short)Math.Clamp((int)MathF.Round(pcm[i] * _gateGain), short.MinValue, short.MaxValue);
        }
    }

    private static float LevelOf(ReadOnlySpan<short> pcm)
    {
        if (pcm.IsEmpty)
            return 0;

        double sum = 0;
        for (var i = 0; i < pcm.Length; i++)
        {
            var n = pcm[i] / 32768.0;
            sum += n * n;
        }

        return (float)Math.Min(1, Math.Sqrt(sum / pcm.Length) * 3.2);
    }
}
