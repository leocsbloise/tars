namespace Tars.App.Vision;

internal sealed class GestureEngine
{
    private GestureCalibration _calibration;
    private GestureClassifier _classifier;
    private RecognizedGesture _holding = RecognizedGesture.None;
    private DateTimeOffset _holdStarted;
    private DateTimeOffset _lastActionAt = DateTimeOffset.MinValue;
    private RecognizedGesture _lastEmitted = RecognizedGesture.None;
    private bool _listeningViaGesture;

    public GestureEngine(GestureCalibration calibration)
    {
        _calibration = calibration;
        _classifier = new GestureClassifier(calibration);
    }

    public bool GesturesEnabled => _calibration.IsComplete
        && _calibration.OpenPalm is not null
        && _calibration.ClosedFist is not null;

    public float HandPresence { get; private set; }

    public HandFeatures LastFeatures { get; private set; } = HandFeatures.Empty;

    public RecognizedGesture LastGesture { get; private set; } = RecognizedGesture.None;

    public float LastConfidence { get; private set; }

    public event Action<GestureAction, RecognizedGesture>? ActionRecognized;

    public void UpdateCalibration(GestureCalibration calibration)
    {
        _calibration = calibration;
        _classifier = new GestureClassifier(calibration);
        ResetHold();
    }

    public void NotifyListeningEnded()
    {
        _listeningViaGesture = false;
    }

    public GestureAction Process(HandFeatures features)
    {
        LastFeatures = features;
        var (gesture, confidence, _) = _classifier.Classify(features);
        LastGesture = gesture;
        LastConfidence = confidence;
        HandPresence = features.Present
            ? Math.Clamp(0.2f + features.Area * 0.8f, 0.2f, 1f)
            : Math.Max(0f, HandPresence - 0.12f);

        if (!GesturesEnabled)
            return GestureAction.None;

        // Pinça é pan da malha — não dispara ouvir/parar/cancelar.
        if (features.IsPinching)
        {
            ResetHold();
            return GestureAction.None;
        }

        var now = DateTimeOffset.UtcNow;
        if ((now - _lastActionAt).TotalMilliseconds < _calibration.CooldownMilliseconds)
            return GestureAction.None;

        if (gesture is RecognizedGesture.None or RecognizedGesture.HandLost
            || confidence < _calibration.ConfidenceThreshold)
        {
            if (_listeningViaGesture && gesture is RecognizedGesture.HandLost)
            {
                ResetHold();
                _listeningViaGesture = false;
                _lastActionAt = now;
                _lastEmitted = RecognizedGesture.HandLost;
                ActionRecognized?.Invoke(GestureAction.ListenStop, RecognizedGesture.HandLost);
                return GestureAction.ListenStop;
            }

            ResetHold();
            return GestureAction.None;
        }

        if (gesture != _holding)
        {
            _holding = gesture;
            _holdStarted = now;
            return GestureAction.None;
        }

        if ((now - _holdStarted).TotalMilliseconds < _calibration.HoldMilliseconds)
            return GestureAction.None;

        if (gesture == _lastEmitted && gesture is not RecognizedGesture.HandLost)
            return GestureAction.None;

        var action = MapAction(gesture);
        if (action == GestureAction.None)
            return GestureAction.None;

        _lastEmitted = gesture;
        _lastActionAt = now;
        ResetHold();

        if (action == GestureAction.ListenStart)
            _listeningViaGesture = true;
        else if (action is GestureAction.ListenStop or GestureAction.Cancel)
            _listeningViaGesture = false;

        ActionRecognized?.Invoke(action, gesture);
        return action;
    }

    private GestureAction MapAction(RecognizedGesture gesture) => gesture switch
    {
        RecognizedGesture.OpenPalm => GestureAction.ListenStart,
        RecognizedGesture.ClosedFist => _listeningViaGesture ? GestureAction.ListenStop : GestureAction.Cancel,
        RecognizedGesture.HandLost => _listeningViaGesture ? GestureAction.ListenStop : GestureAction.None,
        _ => GestureAction.None
    };

    private void ResetHold()
    {
        _holding = RecognizedGesture.None;
        _holdStarted = default;
    }
}
