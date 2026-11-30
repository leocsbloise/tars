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
    private readonly string _legacyProfilePath;
    private WakeProfile? _cached;

    public WakeTemplateStore(string? directory = null)
    {
        _directory = directory
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Tars",
                "Wake");
        Directory.CreateDirectory(_directory);
        _profilePath = Path.Combine(_directory, "tars.profile.json");
        _legacyProfilePath = Path.Combine(_directory, "ei-tars.profile.json");
        MigrateLegacyIfNeeded();
    }

    public string DirectoryPath => _directory;

    public bool HasEnrollment => Load() is { Templates.Count: > 0 };

    public WakeProfile? Load()
    {
        if (_cached is not null)
            return IsCurrentPhrase(_cached) ? _cached : null;

        if (!File.Exists(_profilePath))
            return null;

        try
        {
            var profile = JsonSerializer.Deserialize<WakeProfile>(File.ReadAllText(_profilePath), JsonOptions);
            if (profile is null || !IsCurrentPhrase(profile) || profile.Templates.Count == 0)
            {
                Clear();
                return null;
            }

            _cached = profile;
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
        profile.Phrase = WakeEnrollmentService.Phrase;
        File.WriteAllText(_profilePath, JsonSerializer.Serialize(profile, JsonOptions));
        _cached = profile;
        if (File.Exists(_legacyProfilePath))
            File.Delete(_legacyProfilePath);
    }

    public void Clear()
    {
        _cached = null;
        if (File.Exists(_profilePath))
            File.Delete(_profilePath);
        if (File.Exists(_legacyProfilePath))
            File.Delete(_legacyProfilePath);
    }

    public void InvalidateCache() => _cached = null;

    private void MigrateLegacyIfNeeded()
    {
        // Perfil "Ei Tars" não serve para a frase "Tars".
        if (File.Exists(_legacyProfilePath))
        {
            try { File.Delete(_legacyProfilePath); }
            catch { /* ignore */ }
        }

        if (!File.Exists(_profilePath))
            return;

        try
        {
            var profile = JsonSerializer.Deserialize<WakeProfile>(File.ReadAllText(_profilePath), JsonOptions);
            if (profile is not null && !IsCurrentPhrase(profile))
                Clear();
        }
        catch
        {
            Clear();
        }
    }

    private static bool IsCurrentPhrase(WakeProfile profile) =>
        string.Equals(profile.Phrase?.Trim(), WakeEnrollmentService.Phrase, StringComparison.OrdinalIgnoreCase);
}
