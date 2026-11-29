namespace Tars.App.Vision;

internal sealed class GestureClassifier
{
    private readonly GestureCalibration _calibration;

    public GestureClassifier(GestureCalibration calibration)
    {
        _calibration = calibration;
    }

    public (RecognizedGesture Gesture, float Confidence, HandFeatures Features) Classify(HandFeatures features)
    {
        if (!features.Present)
            return (RecognizedGesture.HandLost, 1f, features);

        if (_calibration.OpenPalm is null || _calibration.ClosedFist is null || !_calibration.IsComplete)
            return ClassifyFromLandmarks(features);

        var palm = _calibration.OpenPalm.ToFeatures();
        var fist = _calibration.ClosedFist.ToFeatures();
        var dPalm = features.DistanceTo(palm);
        var dFist = features.DistanceTo(fist);

        if (dPalm <= _calibration.OpenPalm.Tolerance && dPalm <= dFist)
        {
            var confidence = 1f - Math.Clamp(dPalm / Math.Max(0.01f, _calibration.OpenPalm.Tolerance), 0f, 1f);
            return (RecognizedGesture.OpenPalm, Math.Max(confidence, features.PresenceScore * 0.5f), features);
        }

        if (dFist <= _calibration.ClosedFist.Tolerance && dFist < dPalm)
        {
            var confidence = 1f - Math.Clamp(dFist / Math.Max(0.01f, _calibration.ClosedFist.Tolerance), 0f, 1f);
            return (RecognizedGesture.ClosedFist, Math.Max(confidence, features.PresenceScore * 0.5f), features);
        }

        // Fallback imediato pelos landmarks se a calibração falhar no frame.
        return ClassifyFromLandmarks(features);
    }

    private static (RecognizedGesture Gesture, float Confidence, HandFeatures Features) ClassifyFromLandmarks(HandFeatures features)
    {
        if (features.Hint is RecognizedGesture.OpenPalm or RecognizedGesture.ClosedFist)
            return (features.Hint, Math.Clamp(0.55f + features.PresenceScore * 0.4f, 0.55f, 0.98f), features);

        if (features.ExtendedFingers >= 3)
            return (RecognizedGesture.OpenPalm, 0.6f, features);

        if (features.ExtendedFingers <= 1)
            return (RecognizedGesture.ClosedFist, 0.6f, features);

        return (RecognizedGesture.None, 0.2f, features);
    }
}
