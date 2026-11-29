using NAudio.CoreAudioApi;
using Tars.Protocol;

namespace Tars;

internal static class AudioDevices
{
    public static AudioDeviceInfo[] ListCapture() => List(DataFlow.Capture);

    public static AudioDeviceInfo[] ListRender() => List(DataFlow.Render);

    public static string? DefaultCaptureId() => DefaultId(DataFlow.Capture);

    public static string? DefaultRenderId() => DefaultId(DataFlow.Render);

    public static MMDevice? ResolveCapture(string? deviceId) => Resolve(deviceId, DataFlow.Capture);

    public static MMDevice? ResolveRender(string? deviceId) => Resolve(deviceId, DataFlow.Render);

    private static AudioDeviceInfo[] List(DataFlow flow)
    {
        using var enumerator = new MMDeviceEnumerator();
        return enumerator
            .EnumerateAudioEndPoints(flow, DeviceState.Active)
            .Select(device => new AudioDeviceInfo
            {
                Id = device.ID,
                Name = device.FriendlyName
            })
            .OrderBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static string? DefaultId(DataFlow flow)
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!enumerator.TryGetDefaultAudioEndpoint(flow, Role.Communications, out var device) &&
            !enumerator.TryGetDefaultAudioEndpoint(flow, Role.Multimedia, out device))
            return null;

        using (device)
            return device.ID;
    }

    private static MMDevice? Resolve(string? deviceId, DataFlow flow)
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            try
            {
                return enumerator.GetDevice(deviceId);
            }
            catch
            {
            }
        }

        if (enumerator.TryGetDefaultAudioEndpoint(flow, Role.Communications, out var device))
            return device;

        if (enumerator.TryGetDefaultAudioEndpoint(flow, Role.Multimedia, out device))
            return device;

        return null;
    }
}
