using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tars.App.Vision;

internal sealed class GestureCalibration
{
    public string? CameraId { get; set; }

    public bool MirrorPreview { get; set; } = true;

    public float ConfidenceThreshold { get; set; } = 0.55f;

    public int HoldMilliseconds { get; set; } = 400;

    public int CooldownMilliseconds { get; set; } = 900;

    public bool IsComplete { get; set; }

    public HandPrototype? OpenPalm { get; set; }

    public HandPrototype? ClosedFist { get; set; }
}

internal sealed class HandPrototype
{
    public float CenterX { get; set; }

    public float CenterY { get; set; }

    public float Area { get; set; }

    public float Aspect { get; set; }

    public float Fill { get; set; }

    public float TopHeavy { get; set; }

    public float Tolerance { get; set; } = 0.35f;

    public HandFeatures ToFeatures() =>
        new(true, CenterX, CenterY, Area, Aspect, Fill, TopHeavy, 0, 0, 0, 0, 16f / 9f, 0, 0, 1f, RecognizedGesture.None, 0f);

    public static HandPrototype FromSamples(IReadOnlyList<HandFeatures> samples)
    {
        var present = samples.Where(sample => sample.Present).ToList();
        if (present.Count == 0)
            throw new InvalidOperationException("Sem amostras de mão.");

        var mean = new HandFeatures(
            true,
            present.Average(sample => sample.CenterX),
            present.Average(sample => sample.CenterY),
            present.Average(sample => sample.Area),
            present.Average(sample => sample.Aspect),
            present.Average(sample => sample.Fill),
            present.Average(sample => sample.TopHeavy),
            0, 0, 0, 0,
            present.Average(sample => sample.FrameAspect),
            0,
            (int)Math.Round(present.Average(sample => sample.ExtendedFingers)),
            present.Average(sample => sample.PresenceScore),
            present.GroupBy(sample => sample.Hint).OrderByDescending(g => g.Count()).First().Key,
            0f);

        var spreads = present
            .Select(sample => sample.DistanceTo(mean))
            .OrderBy(value => value)
            .ToList();
        var p90 = spreads[(int)(spreads.Count * 0.9)];
        var tolerance = Math.Clamp(Math.Max(0.18f, p90 * 1.35f), 0.18f, 0.7f);

        return new HandPrototype
        {
            CenterX = mean.CenterX,
            CenterY = mean.CenterY,
            Area = mean.Area,
            Aspect = mean.Aspect,
            Fill = mean.Fill,
            TopHeavy = mean.TopHeavy,
            Tolerance = tolerance
        };
    }
}

internal static class GestureCalibrationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Tars",
        "gesture-calibration.json");

    public static GestureCalibration Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return new GestureCalibration();

            var json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<GestureCalibration>(json, JsonOptions) ?? new GestureCalibration();
        }
        catch
        {
            return new GestureCalibration();
        }
    }

    public static void Save(GestureCalibration calibration)
    {
        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        File.WriteAllText(FilePath, JsonSerializer.Serialize(calibration, JsonOptions));
    }
}
