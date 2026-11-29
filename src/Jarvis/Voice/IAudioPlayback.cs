namespace Jarvis;

internal interface IAudioPlayback
{
    Task PlayAsync(Stream audio, CancellationToken cancellationToken = default, Action<float>? onLevel = null);
}
