namespace Tars;

internal interface IAudioCapture
{
    void SetDeviceId(string? deviceId);

    Task<Stream> CaptureUntilReleaseAsync(CancellationToken cancellationToken = default, Action<float>? onLevel = null);

    /// <summary>
    /// Captures one utterance. When <paramref name="waitForSpeech"/> is true, waits for voice
    /// energy before recording; ends after sustained silence.
    /// </summary>
    /// <param name="endSilence">Override do silêncio de fim; null usa o padrão do microfone (~1 s).</param>
    Task<Stream> CaptureUtteranceAsync(
        CancellationToken cancellationToken = default,
        Action<float>? onLevel = null,
        bool waitForSpeech = false,
        TimeSpan? endSilence = null);
}
