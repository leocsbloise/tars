namespace Tars.Voice.Wake;

/// <summary>Fonte contínua de PCM 16-bit mono 16 kHz para wake word.</summary>
internal interface IAudioFrameSource
{
    int SampleRate { get; }

    /// <summary>Lê o próximo frame (~20–80 ms). Retorna false ao cancelar/encerrar.</summary>
    ValueTask<bool> TryReadAsync(Memory<byte> buffer, CancellationToken cancellationToken);

    /// <summary>Notifica nível RMS normalizado (0–1) para a UI.</summary>
    Action<float>? OnLevel { get; set; }
}
