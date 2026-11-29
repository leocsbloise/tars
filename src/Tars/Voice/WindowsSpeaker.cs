using NAudio.Wave;

namespace Tars;

internal sealed class WindowsSpeaker : IAudioPlayback
{
    private string? _deviceId;

    public void SetDeviceId(string? deviceId) =>
        _deviceId = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId;

    public async Task PlayAsync(Stream audio, CancellationToken cancellationToken = default, Action<float>? onLevel = null)
    {
        var envelope = onLevel is null ? null : AudioLevel.Envelope(audio, 30);
        audio.Position = 0;
        using var reader = new WaveFileReader(audio);

        using var device = AudioDevices.ResolveRender(_deviceId);
        var builder = new WasapiPlayerBuilder();
        if (device is not null)
            builder = builder.WithDevice(device);

        using var output = builder.Build();
        output.Init(reader);
        output.Play();

        var started = System.Diagnostics.Stopwatch.StartNew();
        var reported = -1;

        try
        {
            while (output.PlaybackState == PlaybackState.Playing && !cancellationToken.IsCancellationRequested)
            {
                if (envelope is { Length: > 0 } && onLevel is not null)
                {
                    var index = (int)(started.Elapsed.TotalSeconds * 30);
                    if (index != reported && index < envelope.Length)
                    {
                        reported = index;
                        onLevel(envelope[index]);
                    }
                }

                await Task.Delay(33, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            output.Stop();
        }
    }
}
