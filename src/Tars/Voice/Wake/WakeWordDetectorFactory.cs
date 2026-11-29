namespace Tars.Voice.Wake;

internal sealed class WakeWordDetectorFactory : IWakeWordDetectorFactory
{
    private readonly string _assetsDirectory;
    private readonly IAudioEncoder _encoder;
    private readonly WakeTemplateStore _store;

    public WakeWordDetectorFactory(
        IAudioEncoder encoder,
        WakeTemplateStore store,
        string? assetsDirectory = null)
    {
        _encoder = encoder;
        _store = store;
        _assetsDirectory = assetsDirectory
            ?? Path.Combine(AppContext.BaseDirectory, "Assets", "Wake");
    }

    public IWakeWordDetector Create(WakeEngineKind kind) =>
        kind switch
        {
            WakeEngineKind.Whisper => new WhisperWakeWordDetector(_assetsDirectory),
            WakeEngineKind.Onnx => new OnnxWakeWordDetector(_assetsDirectory),
            _ => new EnrolledWakeWordDetector(_encoder, _store)
        };
}
