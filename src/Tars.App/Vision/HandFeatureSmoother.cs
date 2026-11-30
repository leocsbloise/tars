using System.Diagnostics;

namespace Tars.App.Vision;

/// <summary>
/// Suaviza landmarks (One Euro em posição, EMA no resto) e aplica histerese na pinça.
/// </summary>
internal sealed class HandFeatureSmoother
{
    private const float PinchEnter = 0.58f;
    private const float PinchExit = 0.48f;
    private const float PinchAlpha = 0.42f;
    private const float ScoreAlpha = 0.35f;
    private const float BoundAlpha = 0.40f;

    private readonly OneEuroFilter _x = new(minCutoff: 1.2f, beta: 0.045f);
    private readonly OneEuroFilter _y = new(minCutoff: 1.2f, beta: 0.045f);
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private bool _hasState;
    private bool _pinching;
    private float _pinch;
    private float _score;
    private float _bx;
    private float _by;
    private float _bw;
    private float _bh;
    private long _lastTicks;

    public bool IsPinching => _pinching;

    public HandFeatures Update(HandFeatures raw)
    {
        var now = _clock.ElapsedTicks;
        var dt = _lastTicks == 0
            ? 1f / 12.5f
            : Math.Clamp((now - _lastTicks) / (float)Stopwatch.Frequency, 1f / 60f, 0.12f);
        _lastTicks = now;

        if (!raw.Present)
        {
            Reset();
            return HandFeatures.Empty with { FrameAspect = raw.FrameAspect };
        }

        if (!_hasState)
        {
            _x.Reset(raw.CenterX);
            _y.Reset(raw.CenterY);
            _pinch = raw.PinchAmount;
            _score = raw.PresenceScore;
            _bx = raw.BoundX;
            _by = raw.BoundY;
            _bw = raw.BoundW;
            _bh = raw.BoundH;
            _hasState = true;
            _pinching = raw.PinchAmount >= PinchEnter;
        }
        else
        {
            _pinch = Lerp(_pinch, raw.PinchAmount, PinchAlpha);
            _score = Lerp(_score, raw.PresenceScore, ScoreAlpha);
            _bx = Lerp(_bx, raw.BoundX, BoundAlpha);
            _by = Lerp(_by, raw.BoundY, BoundAlpha);
            _bw = Lerp(_bw, raw.BoundW, BoundAlpha);
            _bh = Lerp(_bh, raw.BoundH, BoundAlpha);
        }

        var cx = Math.Clamp(_x.Filter(raw.CenterX, dt), 0f, 1f);
        var cy = Math.Clamp(_y.Filter(raw.CenterY, dt), 0f, 1f);

        if (_pinching)
        {
            if (_pinch < PinchExit)
                _pinching = false;
        }
        else if (_pinch >= PinchEnter)
        {
            _pinching = true;
        }

        // Garante que IsPinching (threshold 0.55) espelhe a histerese.
        var pinchOut = _pinching
            ? Math.Max(_pinch, 0.56f)
            : Math.Min(_pinch, 0.54f);

        return raw with
        {
            CenterX = cx,
            CenterY = cy,
            BoundX = _bx,
            BoundY = _by,
            BoundW = _bw,
            BoundH = _bh,
            PresenceScore = _score,
            PinchAmount = pinchOut
        };
    }

    public void Reset()
    {
        _hasState = false;
        _pinching = false;
        _pinch = 0f;
        _score = 0f;
        _bx = _by = _bw = _bh = 0f;
        _lastTicks = 0;
        _x.Reset();
        _y.Reset();
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    /// <summary>One Euro Filter — suaviza com cutoff adaptativo à velocidade.</summary>
    private sealed class OneEuroFilter
    {
        private readonly float _minCutoff;
        private readonly float _beta;
        private readonly float _dCutoff;
        private float _x;
        private float _dx;
        private bool _initialized;

        public OneEuroFilter(float minCutoff, float beta, float dCutoff = 1f)
        {
            _minCutoff = minCutoff;
            _beta = beta;
            _dCutoff = dCutoff;
        }

        public void Reset(float value = 0f)
        {
            _x = value;
            _dx = 0f;
            _initialized = false;
        }

        public float Filter(float value, float dt)
        {
            if (!_initialized)
            {
                _initialized = true;
                _x = value;
                _dx = 0f;
                return value;
            }

            var dx = (value - _x) / Math.Max(dt, 1e-4f);
            _dx = ExpSmooth(dt, _dCutoff, _dx, dx);
            var cutoff = _minCutoff + _beta * MathF.Abs(_dx);
            _x = ExpSmooth(dt, cutoff, _x, value);
            return _x;
        }

        private static float ExpSmooth(float dt, float cutoff, float previous, float value)
        {
            var tau = 1f / (2f * MathF.PI * Math.Max(cutoff, 1e-4f));
            var alpha = 1f / (1f + tau / Math.Max(dt, 1e-4f));
            return previous + alpha * (value - previous);
        }
    }
}
