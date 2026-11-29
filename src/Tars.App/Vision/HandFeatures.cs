namespace Tars.App.Vision;

internal readonly record struct HandFeatures(
    bool Present,
    float CenterX,
    float CenterY,
    float Area,
    float Aspect,
    float Fill,
    float TopHeavy,
    float BoundX,
    float BoundY,
    float BoundW,
    float BoundH,
    float FrameAspect,
    int SkinPixels,
    int ExtendedFingers,
    float PresenceScore,
    RecognizedGesture Hint,
    float PinchAmount)
{
    public static HandFeatures Empty { get; } = new(
        false, 0.5f, 0.5f, 0, 1, 0, 0.5f,
        0, 0, 0, 0, 16f / 9f, 0, 0, 0, RecognizedGesture.None, 0f);

    public bool IsPinching => Present && PinchAmount >= 0.55f;

    public float DistanceTo(HandFeatures other)
    {
        if (!Present || !other.Present)
            return float.MaxValue;

        var dx = CenterX - other.CenterX;
        var dy = CenterY - other.CenterY;
        var da = Area - other.Area;
        var as_ = Aspect - other.Aspect;
        var df = Fill - other.Fill;
        var dt = TopHeavy - other.TopHeavy;
        var de = (ExtendedFingers - other.ExtendedFingers) / 5f;
        return MathF.Sqrt(
            dx * dx * 0.25f
            + dy * dy * 0.35f
            + da * da * 1.4f
            + as_ * as_ * 0.5f
            + df * df * 0.8f
            + dt * dt * 0.6f
            + de * de * 2.5f);
    }
}
