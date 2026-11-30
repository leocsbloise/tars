using System.Text.RegularExpressions;
using NAudio.Wave;

namespace Tars.Voice.Wake;

internal static partial class WakeAudio
{
    public const float SpeechThreshold = 0.10f;
    public const float SilenceThreshold = 0.045f;
    public const int SampleRate = 16000;
    public const int FrameBytes = SampleRate / 50 * 2; // 20 ms

    /// <summary>Match estrito da palavra Tars (preferir FN).</summary>
    public static bool LooksLikeTars(string? transcript)
    {
        if (string.IsNullOrWhiteSpace(transcript))
            return false;

        var normalized = CollapseWhitespace().Replace(transcript.Trim().ToLowerInvariant(), " ");
        // Palavra inteira; rejeita se houver muita fala colateral.
        if (!WordTars().IsMatch(normalized))
            return false;

        var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length > 4)
            return false;

        return true;
    }

    public static MemoryStream ToWav(ReadOnlySpan<byte> pcm16Mono)
    {
        var stream = new MemoryStream();
        // leaveOpen: WaveFileWriter não pode fechar o MemoryStream que devolvemos.
        using (var writer = new WaveFileWriter(new IgnoreDisposeStream(stream), new WaveFormat(SampleRate, 16, 1)))
            writer.Write(pcm16Mono);
        stream.Position = 0;
        return stream;
    }

    private sealed class IgnoreDisposeStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        protected override void Dispose(bool disposing) { /* leave inner open */ }
    }

    /// <summary>
    /// Remove silêncio inicial/final (pad do end-of-utterance). QC e MFCC devem usar o resultado.
    /// </summary>
    public static byte[] TrimSilence(ReadOnlySpan<byte> pcm16Mono, float padSec = 0.04f)
    {
        const int windowSamples = 320; // 20 ms
        var windowBytes = windowSamples * 2;
        if (pcm16Mono.Length < windowBytes)
            return pcm16Mono.ToArray();

        var first = -1;
        var lastExclusive = -1;
        for (var i = 0; i + windowBytes <= pcm16Mono.Length; i += windowBytes)
        {
            var level = AudioLevel.FromPcm16(pcm16Mono.Slice(i, windowBytes));
            if (level < SilenceThreshold)
                continue;

            if (first < 0)
                first = i;
            lastExclusive = i + windowBytes;
        }

        if (first < 0 || lastExclusive <= first)
            return [];

        var padBytes = Math.Max(0, (int)(padSec * SampleRate) * 2);
        var start = Math.Max(0, first - padBytes);
        var end = Math.Min(pcm16Mono.Length, lastExclusive + padBytes);
        if (((end - start) & 1) != 0)
            end--;

        return pcm16Mono.Slice(start, end - start).ToArray();
    }

    public static float[] BuildEnvelopeFeatures(ReadOnlySpan<byte> pcm16Mono)
    {
        // [durationSec, peak, meanSpeech, peakCountNorm, attack, release]
        var samples = pcm16Mono.Length / 2;
        var duration = samples / (float)SampleRate;
        if (samples < 8)
            return [duration, 0, 0, 0, 0, 0];

        const int window = 320; // 20 ms
        var peaks = 0;
        float peak = 0, sum = 0;
        var speechWindows = 0;
        float firstSpeech = -1, lastSpeech = -1;
        var prev = 0f;
        var rising = false;

        for (var i = 0; i + window * 2 <= pcm16Mono.Length; i += window * 2)
        {
            var level = AudioLevel.FromPcm16(pcm16Mono.Slice(i, window * 2));
            peak = Math.Max(peak, level);
            if (level >= SilenceThreshold)
            {
                sum += level;
                speechWindows++;
                var t = i / (float)(SampleRate * 2);
                if (firstSpeech < 0)
                    firstSpeech = t;
                lastSpeech = t;
            }

            if (!rising && level > prev + 0.04f && level >= SpeechThreshold)
            {
                rising = true;
                peaks++;
            }
            else if (rising && level + 0.03f < prev)
            {
                rising = false;
            }

            prev = level;
        }

        var mean = speechWindows > 0 ? sum / speechWindows : 0f;
        var attack = firstSpeech < 0 ? 0f : firstSpeech;
        var release = lastSpeech < 0 || firstSpeech < 0 ? 0f : Math.Max(0, duration - lastSpeech);
        var peakCountNorm = Math.Clamp(peaks / 3f, 0, 1);
        return [duration, peak, mean, peakCountNorm, attack, release];
    }

    /// <summary>
    /// Score 0–1 para perfil de enunciado curto tipo "Tars". Limiar alto no detector.
    /// </summary>
    public static float ScoreShortWakeEnvelope(ReadOnlySpan<float> features)
    {
        var duration = features[0];
        var peak = features[1];
        var mean = features[2];
        var peakCount = features[3];
        var attack = features[4];
        var release = features[5];

        // "Tars" ~0.25–0.85 s; rejeita falas longas (FN > FP).
        if (duration < 0.22f || duration > 0.95f)
            return 0f;
        if (peak < 0.14f || mean < 0.07f)
            return 0f;
        if (peakCount > 0.85f) // muitas sílabas / picos
            return 0f;
        if (attack > 0.35f || release > 0.45f)
            return 0f;

        var durationScore = 1f - Math.Abs(duration - 0.45f) / 0.45f;
        var energyScore = Math.Clamp((peak - 0.14f) / 0.35f, 0, 1);
        var simplicity = 1f - peakCount;
        var trim = 1f - Math.Clamp((attack + release) / 0.7f, 0, 1);
        return Math.Clamp(0.28f * durationScore + 0.32f * energyScore + 0.25f * simplicity + 0.15f * trim, 0, 1);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex CollapseWhitespace();

    [GeneratedRegex(@"\btars\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WordTars();
}
