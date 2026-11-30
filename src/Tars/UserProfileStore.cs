using System.Globalization;
using System.Text.Json;

namespace Tars;

internal sealed class UserProfile
{
    public string PreferredName { get; set; } = "";
    public DateOnly BirthDate { get; set; }
    public string LocationLabel { get; set; } = "";
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double AccuracyMeters { get; set; }
    public DateTimeOffset CompletedUtc { get; set; }
}

internal sealed class UserProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _path;

    public UserProfileStore(string? directory = null)
    {
        var root = directory ?? System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Tars");
        Directory.CreateDirectory(root);
        _path = System.IO.Path.Combine(root, "user-profile.json");
    }

    public string FilePath => _path;

    public UserProfile? Load()
    {
        if (!File.Exists(_path))
            return null;

        try
        {
            var json = File.ReadAllText(_path);
            return JsonSerializer.Deserialize<UserProfile>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public bool IsComplete()
    {
        var profile = Load();
        return profile is not null
            && !string.IsNullOrWhiteSpace(profile.PreferredName)
            && profile.BirthDate != default
            && !string.IsNullOrWhiteSpace(profile.LocationLabel);
    }

    public void Save(UserProfile profile)
    {
        profile.CompletedUtc = DateTimeOffset.UtcNow;
        var json = JsonSerializer.Serialize(profile, JsonOptions);
        File.WriteAllText(_path, json);
    }

    public string? RenderSystemBlock()
    {
        var profile = Load();
        if (profile is null || string.IsNullOrWhiteSpace(profile.PreferredName))
            return null;

        var culture = CultureInfo.GetCultureInfo("pt-BR");
        return
            $"""
            Perfil do usuário (preenchido no onboarding; trate como verdade permanente):
            - Nome preferido: {profile.PreferredName}
            - Data de nascimento: {profile.BirthDate.ToString("dd/MM/yyyy", culture)}
            - Localização confirmada: {profile.LocationLabel}
            - Coordenadas: {profile.Latitude.ToString("F5", CultureInfo.InvariantCulture)}, {profile.Longitude.ToString("F5", CultureInfo.InvariantCulture)} (precisão ~{profile.AccuracyMeters:F0}m)
            - Idioma: pt-BR
            - Onboarding: completo em {profile.CompletedUtc:o}
            """;
    }
}
