using NAudio.Wave;

namespace Jarvis;

internal static class AudioLevel
{
    public static float FromPcm16(ReadOnlySpan<byte> data)
    {
        var samples = data.Length / 2;
        if (samples == 0)
            return 0;

        double sum = 0;
        for (var i = 0; i + 1 < data.Length; i += 2)
        {
            var sample = (short)(data[i] | (data[i + 1] << 8));
            var normalized = sample / 32768.0;
            sum += normalized * normalized;
        }

        return (float)Math.Min(1, Math.Sqrt(sum / samples) * 3.2);
    }

    public static float[] Envelope(Stream wav, int windowsPerSecond)
    {
        wav.Position = 0;
        using var reader = new WaveFileReader(wav);
        var windowSamples = Math.Max(1, reader.WaveFormat.SampleRate / windowsPerSecond);
        var buffer = new byte[windowSamples * reader.WaveFormat.BlockAlign];
        var levels = new List<float>();

        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            var span = buffer.AsSpan(0, read);
            levels.Add(reader.WaveFormat.BitsPerSample == 32
                ? FromFloat(span)
                : FromPcm16(span));
        }

        wav.Position = 0;
        return levels.ToArray();
    }

    private static float FromFloat(ReadOnlySpan<byte> data)
    {
        var samples = data.Length / 4;
        if (samples == 0)
            return 0;

        double sum = 0;
        for (var i = 0; i + 3 < data.Length; i += 4)
        {
            var sample = BitConverter.ToSingle(data.Slice(i, 4));
            sum += sample * sample;
        }

        return (float)Math.Min(1, Math.Sqrt(sum / samples) * 3.2);
    }
}
