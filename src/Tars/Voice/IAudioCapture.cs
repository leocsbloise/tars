namespace Tars;

internal interface IAudioCapture
{
    void SetDeviceId(string? deviceId);

    Task<Stream> CaptureUntilReleaseAsync(CancellationToken cancellationToken = default, Action<float>? onLevel = null);

    /// <summary>
    /// Captures one utterance. When <paramref name="waitForSpeech"/> is true, waits for voice
    /// energy before recording; ends after sustained silence.
    /// </summary>
    Task<Stream> CaptureUtteranceAsync(
        CancellationToken cancellationToken = default,
        Action<float>? onLevel = null,
        bool waitForSpeech = false);
}
