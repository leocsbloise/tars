using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tars.Voice.Wake;

internal sealed class WakeProfile
{
    public string Phrase { get; set; } = WakeEnrollmentService.Phrase;

    public float Threshold { get; set; } = 0.85f;

    public float[] MeanEmbedding { get; set; } = [];

    public List<float[]> Templates { get; set; } = [];

    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

internal sealed class WakeTemplateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly string _directory;
    private readonly string _profilePath;
    private WakeProfile? _cached;

    public WakeTemplateStore(string? directory = null)
    {
        _directory = directory
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Tars",
                "Wake");
        Directory.CreateDirectory(_directory);
        _profilePath = Path.Combine(_directory, "ei-tars.profile.json");
    }

    public string DirectoryPath => _directory;

    public bool HasEnrollment => Load() is { Templates.Count: > 0 };

    public WakeProfile? Load()
    {
        if (_cached is not null)
            return _cached;

        if (!File.Exists(_profilePath))
            return null;

        try
        {
            _cached = JsonSerializer.Deserialize<WakeProfile>(File.ReadAllText(_profilePath), JsonOptions);
            return _cached;
        }
        catch
        {
            return null;
        }
    }

    public void Save(WakeProfile profile)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_profilePath, JsonSerializer.Serialize(profile, JsonOptions));
        _cached = profile;
    }

    public void Clear()
    {
        _cached = null;
        if (File.Exists(_profilePath))
            File.Delete(_profilePath);
    }

    public void InvalidateCache() => _cached = null;
}
