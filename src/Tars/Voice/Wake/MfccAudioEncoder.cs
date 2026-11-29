namespace Tars.Voice.Wake;

/// <summary>
/// Encoder local: MFCC + estatísticas de envelope (substituto do embedding ONNX
/// até empacotar mel→embedding pré-treinado na mesma interface).
/// </summary>
internal sealed class MfccAudioEncoder : IAudioEncoder
{
    private const int SampleRate = WakeAudio.SampleRate;
    private const int FrameSize = 512;
    private const int HopSize = 160;
    private const int MelBands = 26;
    private const int MfccCount = 13;

    // mean(13) + std(13) + envelope(6) = 32
    public int Dimension => MfccCount * 2 + 6;

    public float[] Encode(ReadOnlySpan<byte> pcm16Mono)
    {
        var samples = PcmToFloat(pcm16Mono);
        if (samples.Length < FrameSize)
            return new float[Dimension];

        var mfccs = ExtractMfccFrames(samples);
        var embedding = new float[Dimension];
        if (mfccs.Count == 0)
            return embedding;

        for (var c = 0; c < MfccCount; c++)
        {
            double sum = 0, sumSq = 0;
            foreach (var frame in mfccs)
            {
                sum += frame[c];
                sumSq += frame[c] * frame[c];
            }

            var mean = (float)(sum / mfccs.Count);
            var variance = Math.Max(0, sumSq / mfccs.Count - mean * mean);
            embedding[c] = mean;
            embedding[MfccCount + c] = (float)Math.Sqrt(variance);
        }

        var envelope = WakeAudio.BuildEnvelopeFeatures(pcm16Mono);
        for (var i = 0; i < envelope.Length; i++)
            embedding[MfccCount * 2 + i] = envelope[i];

        NormalizeL2(embedding);
        return embedding;
    }

    public static float CosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length == 0 || a.Length != b.Length)
            return 0f;

        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }

        if (na < 1e-12 || nb < 1e-12)
            return 0f;

        return (float)Math.Clamp(dot / (Math.Sqrt(na) * Math.Sqrt(nb)), -1, 1);
    }

    private static float[] PcmToFloat(ReadOnlySpan<byte> pcm)
    {
        var samples = new float[pcm.Length / 2];
        for (var i = 0; i < samples.Length; i++)
        {
            var sample = (short)(pcm[i * 2] | (pcm[i * 2 + 1] << 8));
            samples[i] = sample / 32768f;
        }

        return samples;
    }

    private List<float[]> ExtractMfccFrames(float[] samples)
    {
        var melFilters = BuildMelFilterbank();
        var frames = new List<float[]>();
        var window = Hann(FrameSize);
        var spectrum = new float[FrameSize / 2 + 1];

        for (var start = 0; start + FrameSize <= samples.Length; start += HopSize)
        {
            var frame = new float[FrameSize];
            for (var i = 0; i < FrameSize; i++)
                frame[i] = samples[start + i] * window[i];

            MagnitudeSpectrum(frame, spectrum);
            var mel = ApplyMel(spectrum, melFilters);
            var logMel = new float[MelBands];
            for (var i = 0; i < MelBands; i++)
                logMel[i] = MathF.Log(Math.Max(1e-10f, mel[i]));

            frames.Add(Dct(logMel, MfccCount));
        }

        return frames;
    }

    private static float[] Hann(int n)
    {
        var w = new float[n];
        for (var i = 0; i < n; i++)
            w[i] = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / (n - 1)));
        return w;
    }

    private static void MagnitudeSpectrum(float[] frame, float[] spectrum)
    {
        // DFT real simplificado (N=512 é ok para enrollment/wake curto).
        var n = frame.Length;
        for (var k = 0; k < spectrum.Length; k++)
        {
            double re = 0, im = 0;
            for (var t = 0; t < n; t++)
            {
                var angle = 2.0 * Math.PI * k * t / n;
                re += frame[t] * Math.Cos(angle);
                im -= frame[t] * Math.Sin(angle);
            }

            spectrum[k] = (float)Math.Sqrt(re * re + im * im);
        }
    }

    private static float[][] BuildMelFilterbank()
    {
        static float HzToMel(float hz) => 2595f * MathF.Log10(1f + hz / 700f);
        static float MelToHz(float mel) => 700f * (MathF.Pow(10f, mel / 2595f) - 1f);

        var fftBins = FrameSize / 2 + 1;
        var lowMel = HzToMel(0);
        var highMel = HzToMel(SampleRate / 2f);
        var points = new float[MelBands + 2];
        for (var i = 0; i < points.Length; i++)
            points[i] = MelToHz(lowMel + (highMel - lowMel) * i / (MelBands + 1));

        var bins = new int[points.Length];
        for (var i = 0; i < points.Length; i++)
            bins[i] = Math.Clamp((int)MathF.Floor((FrameSize + 1) * points[i] / SampleRate), 0, fftBins - 1);

        var filters = new float[MelBands][];
        for (var m = 0; m < MelBands; m++)
        {
            filters[m] = new float[fftBins];
            var left = bins[m];
            var center = bins[m + 1];
            var right = bins[m + 2];
            for (var k = left; k < center; k++)
                filters[m][k] = center == left ? 0 : (k - left) / (float)(center - left);
            for (var k = center; k < right; k++)
                filters[m][k] = right == center ? 0 : (right - k) / (float)(right - center);
        }

        return filters;
    }

    private static float[] ApplyMel(float[] spectrum, float[][] filters)
    {
        var mel = new float[filters.Length];
        for (var m = 0; m < filters.Length; m++)
        {
            double sum = 0;
            var f = filters[m];
            for (var k = 0; k < spectrum.Length; k++)
                sum += spectrum[k] * f[k];
            mel[m] = (float)sum;
        }

        return mel;
    }

    private static float[] Dct(float[] input, int coefficients)
    {
        var output = new float[coefficients];
        var n = input.Length;
        for (var k = 0; k < coefficients; k++)
        {
            double sum = 0;
            for (var i = 0; i < n; i++)
                sum += input[i] * Math.Cos(Math.PI * k * (2 * i + 1) / (2.0 * n));
            output[k] = (float)sum;
        }

        return output;
    }

    private static void NormalizeL2(Span<float> vector)
    {
        double sumSq = 0;
        foreach (var v in vector)
            sumSq += v * v;
        var norm = Math.Sqrt(sumSq);
        if (norm < 1e-12)
            return;
        for (var i = 0; i < vector.Length; i++)
            vector[i] = (float)(vector[i] / norm);
    }
}
