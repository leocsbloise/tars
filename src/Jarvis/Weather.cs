using System.ComponentModel;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Jarvis;

internal static class Weather
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    [Description("Busca o clima atual de uma coordenada. A fonte e a Open-Meteo, gratuita e com cobertura no Brasil. Use a latitude e a longitude, por exemplo as retornadas por get_current_location.")]
    public static async Task<WeatherReport> GetCurrentAsync(
        [Description("Latitude em graus decimais, de -90 a 90.")] double latitude,
        [Description("Longitude em graus decimais, de -180 a 180.")] double longitude,
        CancellationToken cancellationToken = default)
    {
        if (latitude is < -90 or > 90)
            throw new ArgumentOutOfRangeException(nameof(latitude), "A latitude precisa estar entre -90 e 90.");

        if (longitude is < -180 or > 180)
            throw new ArgumentOutOfRangeException(nameof(longitude), "A longitude precisa estar entre -180 e 180.");

        var url =
            "https://api.open-meteo.com/v1/forecast" +
            $"?latitude={latitude.ToString(CultureInfo.InvariantCulture)}" +
            $"&longitude={longitude.ToString(CultureInfo.InvariantCulture)}" +
            "&current=temperature_2m,relative_humidity_2m,apparent_temperature,weather_code,wind_speed_10m,precipitation" +
            "&timezone=auto";

        var forecast = await Http.GetFromJsonAsync<OpenMeteoForecast>(url, cancellationToken)
            ?? throw new InvalidOperationException("A Open-Meteo nao retornou o clima.");

        var current = forecast.Current;

        return new WeatherReport(
            forecast.Latitude,
            forecast.Longitude,
            forecast.Timezone,
            current.Time,
            current.TemperatureCelsius,
            current.ApparentTemperatureCelsius,
            current.RelativeHumidityPercent,
            current.WindSpeedKilometersPerHour,
            current.PrecipitationMillimeters,
            Describe(current.WeatherCode));
    }

    private static string Describe(int weatherCode) => weatherCode switch
    {
        0 => "ceu limpo",
        1 => "predominantemente limpo",
        2 => "parcialmente nublado",
        3 => "nublado",
        45 => "nevoeiro",
        48 => "nevoeiro com geada",
        51 => "garoa fraca",
        53 => "garoa moderada",
        55 => "garoa forte",
        56 => "garoa congelante fraca",
        57 => "garoa congelante forte",
        61 => "chuva fraca",
        63 => "chuva moderada",
        65 => "chuva forte",
        66 => "chuva congelante fraca",
        67 => "chuva congelante forte",
        71 => "neve fraca",
        73 => "neve moderada",
        75 => "neve forte",
        77 => "graos de neve",
        80 => "pancadas de chuva fracas",
        81 => "pancadas de chuva moderadas",
        82 => "pancadas de chuva fortes",
        85 => "pancadas de neve fracas",
        86 => "pancadas de neve fortes",
        95 => "trovoada",
        96 => "trovoada com granizo fraco",
        99 => "trovoada com granizo forte",
        _ => "condicao desconhecida"
    };

    private sealed class OpenMeteoForecast
    {
        [JsonPropertyName("latitude")]
        public double Latitude { get; set; }

        [JsonPropertyName("longitude")]
        public double Longitude { get; set; }

        [JsonPropertyName("timezone")]
        public string Timezone { get; set; } = "";

        [JsonPropertyName("current")]
        public OpenMeteoCurrent Current { get; set; } = new();
    }

    private sealed class OpenMeteoCurrent
    {
        [JsonPropertyName("time")]
        public string Time { get; set; } = "";

        [JsonPropertyName("temperature_2m")]
        public double TemperatureCelsius { get; set; }

        [JsonPropertyName("apparent_temperature")]
        public double ApparentTemperatureCelsius { get; set; }

        [JsonPropertyName("relative_humidity_2m")]
        public int RelativeHumidityPercent { get; set; }

        [JsonPropertyName("wind_speed_10m")]
        public double WindSpeedKilometersPerHour { get; set; }

        [JsonPropertyName("precipitation")]
        public double PrecipitationMillimeters { get; set; }

        [JsonPropertyName("weather_code")]
        public int WeatherCode { get; set; }
    }
}

internal readonly record struct WeatherReport(
    double Latitude,
    double Longitude,
    string Timezone,
    string ObservedAtLocal,
    double TemperatureCelsius,
    double ApparentTemperatureCelsius,
    int RelativeHumidityPercent,
    double WindSpeedKilometersPerHour,
    double PrecipitationMillimeters,
    string Condition);
