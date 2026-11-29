namespace Tars.Voice.Wake;

internal interface IAudioEncoder
{
    int Dimension { get; }

    /// <summary>PCM 16-bit mono 16 kHz → embedding L2-normalizado.</summary>
    float[] Encode(ReadOnlySpan<byte> pcm16Mono);
}
