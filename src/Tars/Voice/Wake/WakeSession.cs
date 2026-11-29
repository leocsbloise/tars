namespace Tars.Voice.Wake;

/// <summary>Mantém o detector ativo e permite trocar o motor sem espalhar ifs no host.</summary>
internal sealed class WakeSession : IAsyncDisposable
{
    private readonly IWakeWordDetectorFactory _factory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IWakeWordDetector _detector;
    private WakeEngineKind _kind;

    public WakeSession(IWakeWordDetectorFactory factory, WakeEngineKind initial)
    {
        _factory = factory;
        _kind = initial;
        _detector = factory.Create(initial);
    }

    public WakeEngineKind Kind => _kind;

    public async Task WaitForWakeAsync(IAudioFrameSource source, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        IWakeWordDetector detector;
        try
        {
            detector = _detector;
        }
        finally
        {
            _gate.Release();
        }

        await detector.WaitForWakeAsync(source, cancellationToken);
    }

    public async Task SwitchEngineAsync(WakeEngineKind kind, CancellationToken cancellationToken = default)
    {
        if (kind == _kind)
            return;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (kind == _kind)
                return;

            var next = _factory.Create(kind);
            var previous = _detector;
            _detector = next;
            _kind = kind;
            await previous.DisposeAsync();
            Console.WriteLine($"Wake engine: {WakeEngineKindParser.DisplayName(kind)}");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await _detector.DisposeAsync();
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }
}
