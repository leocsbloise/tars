using System.ComponentModel;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Tars;

/// <summary>
/// Reverse geocoding gratuito via Nominatim (OpenStreetMap).
/// Google Geocoding exige conta de faturamento mesmo no free tier — não usamos aqui.
/// </summary>
internal static class ReverseGeocoding
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        // Política Nominatim: User-Agent identificável obrigatório.
        http.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Tars/1.0 (personal Windows assistant; reverse-geocode)");
        http.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue("pt-BR"));
        http.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue("pt", 0.9));
        http.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue("en", 0.5));
        return http;
    }

    [Description(
        "A partir de latitude e longitude, recupera nome legivel do lugar: bairro/regiao, cidade, estado e pais. " +
        "Fonte gratuita Nominatim/OpenStreetMap (sem chave). Use apos get_current_location.")]
    public static async Task<PlaceName> ResolveAsync(
        [Description("Latitude em graus decimais, de -90 a 90.")] double latitude,
        [Description("Longitude em graus decimais, de -180 a 180.")] double longitude,
        CancellationToken cancellationToken = default)
    {
        if (latitude is < -90 or > 90)
            throw new ArgumentOutOfRangeException(nameof(latitude), "A latitude precisa estar entre -90 e 90.");

        if (longitude is < -180 or > 180)
            throw new ArgumentOutOfRangeException(nameof(longitude), "A longitude precisa estar entre -180 e 180.");

        var url =
            "https://nominatim.openstreetmap.org/reverse" +
            $"?lat={latitude.ToString(CultureInfo.InvariantCulture)}" +
            $"&lon={longitude.ToString(CultureInfo.InvariantCulture)}" +
            "&format=jsonv2" +
            "&addressdetails=1" +
            "&zoom=18";

        using var response = await Http.GetAsync(url, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException(
                $"Nominatim retornou {(int)response.StatusCode}: {Truncate(body, 180)}");
        }

        var payload = await response.Content.ReadFromJsonAsync<NominatimReverse>(cancellationToken)
            ?? throw new InvalidOperationException("Nominatim nao retornou dados de lugar.");

        if (payload.Error is not null)
            throw new InvalidOperationException($"Nominatim: {payload.Error}");

        var address = payload.Address ?? new NominatimAddress();
        var neighbourhood = FirstNonEmpty(
            address.Neighbourhood,
            address.Suburb,
            address.Quarter,
            address.CityDistrict,
            address.Residential);
        var city = FirstNonEmpty(
            address.City,
            address.Town,
            address.Municipality,
            address.Village,
            address.County);
        var state = FirstNonEmpty(address.State, address.Region);
        var country = address.Country;
        var road = FirstNonEmpty(address.Road, address.Pedestrian, address.Path);
        var display = payload.DisplayName?.Trim() ?? "";
        var label = BuildLabel(neighbourhood, city, state, country, road, display);

        return new PlaceName(
            latitude,
            longitude,
            neighbourhood,
            city,
            state,
            country,
            road,
            address.Postcode,
            display,
            label);
    }

    private static string BuildLabel(
        string? neighbourhood,
        string? city,
        string? state,
        string? country,
        string? road,
        string display)
    {
        // Preferência BR: "Bairro, Cidade - UF"
        if (!string.IsNullOrWhiteSpace(neighbourhood) && !string.IsNullOrWhiteSpace(city))
        {
            return string.IsNullOrWhiteSpace(state)
                ? $"{neighbourhood}, {city}"
                : $"{neighbourhood}, {city} - {state}";
        }

        if (!string.IsNullOrWhiteSpace(city) && !string.IsNullOrWhiteSpace(state))
            return $"{city} - {state}";

        if (!string.IsNullOrWhiteSpace(city))
            return city;

        if (!string.IsNullOrWhiteSpace(road) && !string.IsNullOrWhiteSpace(state))
            return $"{road}, {state}";

        if (!string.IsNullOrWhiteSpace(display))
        {
            var parts = display.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3)
                return $"{parts[0]}, {parts[1]} - {parts[^2]}";
            if (parts.Length >= 2)
                return $"{parts[0]}, {parts[1]}";
            return parts[0];
        }

        return country ?? "Local desconhecido";
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }

        return null;
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";

    private sealed class NominatimReverse
    {
        [JsonPropertyName("display_name")]
        public string? DisplayName { get; set; }

        [JsonPropertyName("address")]
        public NominatimAddress? Address { get; set; }

        [JsonPropertyName("error")]
        public string? Error { get; set; }
    }

    private sealed class NominatimAddress
    {
        [JsonPropertyName("road")]
        public string? Road { get; set; }

        [JsonPropertyName("pedestrian")]
        public string? Pedestrian { get; set; }

        [JsonPropertyName("path")]
        public string? Path { get; set; }

        [JsonPropertyName("neighbourhood")]
        public string? Neighbourhood { get; set; }

        [JsonPropertyName("suburb")]
        public string? Suburb { get; set; }

        [JsonPropertyName("quarter")]
        public string? Quarter { get; set; }

        [JsonPropertyName("city_district")]
        public string? CityDistrict { get; set; }

        [JsonPropertyName("residential")]
        public string? Residential { get; set; }

        [JsonPropertyName("city")]
        public string? City { get; set; }

        [JsonPropertyName("town")]
        public string? Town { get; set; }

        [JsonPropertyName("municipality")]
        public string? Municipality { get; set; }

        [JsonPropertyName("village")]
        public string? Village { get; set; }

        [JsonPropertyName("county")]
        public string? County { get; set; }

        [JsonPropertyName("state")]
        public string? State { get; set; }

        [JsonPropertyName("region")]
        public string? Region { get; set; }

        [JsonPropertyName("postcode")]
        public string? Postcode { get; set; }

        [JsonPropertyName("country")]
        public string? Country { get; set; }
    }
}

internal sealed record PlaceName(
    double Latitude,
    double Longitude,
    string? Neighbourhood,
    string? City,
    string? State,
    string? Country,
    string? Road,
    string? Postcode,
    string DisplayName,
    string Label);
