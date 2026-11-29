namespace Jarvis;

internal interface IAudioCapture
{
    Task<Stream> CaptureUntilReleaseAsync(CancellationToken cancellationToken = default, Action<float>? onLevel = null);
}
