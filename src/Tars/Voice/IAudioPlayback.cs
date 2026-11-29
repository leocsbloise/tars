namespace Tars;

internal interface IAudioPlayback
{
    void SetDeviceId(string? deviceId);

    Task PlayAsync(Stream audio, CancellationToken cancellationToken = default, Action<float>? onLevel = null);
}
