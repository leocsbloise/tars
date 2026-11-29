namespace Tars.Voice.Wake;

internal interface IWakeWordDetector : IAsyncDisposable
{
    WakeEngineKind Kind { get; }

    /// <summary>
    /// Bloqueia até detectar a palavra "Tars" com confiança alta (preferindo FN a FP).
    /// </summary>
    Task WaitForWakeAsync(IAudioFrameSource source, CancellationToken cancellationToken);
}

internal interface IWakeWordDetectorFactory
{
    IWakeWordDetector Create(WakeEngineKind kind);
}
