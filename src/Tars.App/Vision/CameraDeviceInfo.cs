using Windows.Devices.Enumeration;

namespace Tars.App.Vision;

internal sealed record CameraDeviceOption(string Id, string Name)
{
    public override string ToString() => Name;

    public static async Task<IReadOnlyList<CameraDeviceOption>> EnumerateAsync()
    {
        var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
        return devices
            .Select(device => new CameraDeviceOption(device.Id, device.Name))
            .OrderBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
