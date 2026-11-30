using System.Text.Json;

namespace Tars.App;

internal sealed class AtmosphereSettings
{
    public bool Enabled { get; set; }
    public string TrackPath { get; set; } = "";
    public double Volume { get; set; } = 0.18;
}

internal static class AtmosphereSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly string DefaultTrackFileName =
        "Hans_Zimmer_-_Interstellar_Main_Theme_OST_INTERSTELLER_(mp3.pm).mp3";

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Tars",
        "atmosphere.json");

    public static AtmosphereSettings Load()
    {
        AtmosphereSettings settings;
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                settings = JsonSerializer.Deserialize<AtmosphereSettings>(json, JsonOptions)
                    ?? new AtmosphereSettings();
            }
            else
            {
                settings = new AtmosphereSettings();
            }
        }
        catch
        {
            settings = new AtmosphereSettings();
        }

        if (string.IsNullOrWhiteSpace(settings.TrackPath))
            settings.TrackPath = ResolveDefaultTrackPath() ?? "";

        settings.Volume = Math.Clamp(settings.Volume <= 0 ? 0.18 : settings.Volume, 0.05, 0.45);
        return settings;
    }

    public static void Save(AtmosphereSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        if (string.IsNullOrWhiteSpace(settings.TrackPath))
            settings.TrackPath = ResolveDefaultTrackPath() ?? "";

        settings.Volume = Math.Clamp(settings.Volume, 0.05, 0.45);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, JsonOptions));
    }

    public static string? ResolveDefaultTrackPath()
    {
        var downloads = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads",
            DefaultTrackFileName);
        return File.Exists(downloads) ? downloads : null;
    }
}
