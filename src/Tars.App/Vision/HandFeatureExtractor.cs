namespace Tars.App.Vision;

internal static class HandFeatureExtractor
{
    public static (float X, float Y, float W, float H)? TryBounds(HandFeatures features)
    {
        if (!features.Present || features.BoundW <= 0 || features.BoundH <= 0)
            return null;

        return (features.BoundX, features.BoundY, features.BoundW, features.BoundH);
    }

    public static (double Left, double Top, double Width, double Height)? MapToUniformHost(
        HandFeatures features,
        double hostWidth,
        double hostHeight)
    {
        var bounds = TryBounds(features);
        if (bounds is null || hostWidth <= 1 || hostHeight <= 1)
            return null;

        var aspect = features.FrameAspect <= 0.01f ? 16f / 9f : features.FrameAspect;
        double contentW;
        double contentH;
        double offsetX;
        double offsetY;
        if (hostWidth / hostHeight > aspect)
        {
            contentH = hostHeight;
            contentW = hostHeight * aspect;
            offsetX = (hostWidth - contentW) * 0.5;
            offsetY = 0;
        }
        else
        {
            contentW = hostWidth;
            contentH = hostWidth / aspect;
            offsetX = 0;
            offsetY = (hostHeight - contentH) * 0.5;
        }

        var (x, y, w, h) = bounds.Value;
        return (
            offsetX + x * contentW,
            offsetY + y * contentH,
            Math.Max(20, w * contentW),
            Math.Max(20, h * contentH));
    }
}
