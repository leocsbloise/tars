using System.Text.Json;

namespace Tars.Voice.Dsp;

internal sealed class MicGateCalibration
{
    public float GateOpen { get; set; } = 0.08f;
    public float GateClose { get; set; } = 0.04f;
    public int HoldMs { get; set; } = 100;
    public float NoisePeak { get; set; }
    public float SpeechMedian { get; set; }
    public DateTimeOffset? CalibratedAt { get; set; }
}

internal static class MicGateCalibrationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Tars",
        "mic-gate-calibration.json");

    public static MicGateCalibration? Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return null;

            var json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<MicGateCalibration>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static void Save(MicGateCalibration calibration)
    {
        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        File.WriteAllText(FilePath, JsonSerializer.Serialize(calibration, JsonOptions));
    }
}
