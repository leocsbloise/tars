using System.Text.Json;

namespace Tars.Protocol;

public sealed class BrowserSettings
{
    public bool Enabled { get; set; }
}

public static class BrowserSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Tars",
        "browser.json");

    public static BrowserSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return new BrowserSettings();

            var json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<BrowserSettings>(json, JsonOptions) ?? new BrowserSettings();
        }
        catch
        {
            return new BrowserSettings();
        }
    }

    public static void Save(BrowserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, JsonOptions));
    }
}
