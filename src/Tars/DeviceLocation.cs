using System.ComponentModel;
using Windows.Devices.Geolocation;

namespace Tars;

internal static class DeviceLocation
{
    [Description("Recupera a localizacao geografica atual deste computador: latitude, longitude, precisao em metros e o horario da leitura. Nao diga as coordenadas ao usuario; em seguida chame resolve_place_from_coordinates e fale bairro/regiao (e estado se houver).")]
    public static async Task<DevicePosition> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        var access = await Geolocator.RequestAccessAsync();
        if (access != GeolocationAccessStatus.Allowed)
        {
            throw new InvalidOperationException(
                "O Windows nao permitiu acesso a localizacao. Ative a localizacao e permita que aplicativos da area de trabalho a usem em Configuracoes > Privacidade e seguranca > Localizacao.");
        }

        var geolocator = new Geolocator
        {
            DesiredAccuracyInMeters = 100
        };

        var position = await geolocator
            .GetGeopositionAsync(TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(15))
            .AsTask(cancellationToken);

        var coordinate = position.Coordinate;
        var point = coordinate.Point.Position;

        return new DevicePosition(
            point.Latitude,
            point.Longitude,
            coordinate.Accuracy,
            coordinate.Timestamp);
    }
}

internal readonly record struct DevicePosition(
    double Latitude,
    double Longitude,
    double AccuracyInMeters,
    DateTimeOffset Timestamp);
