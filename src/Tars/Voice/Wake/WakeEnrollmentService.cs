using Tars.Protocol;

namespace Tars.Voice.Wake;

internal sealed class EnrollmentSampleResult
{
    public bool Accepted { get; init; }
    public string? Error { get; init; }
    public int AcceptedCount { get; init; }
    public int TargetCount { get; init; }
    public bool ReadyToCommit { get; init; }
}

internal sealed class WakeEnrollmentService
{
    public const string Phrase = WakeEnrollmentDefaults.Phrase;
    public const int TargetSamples = WakeEnrollmentDefaults.TargetSamples;
    public const int MinimumSamples = WakeEnrollmentDefaults.MinimumSamples;
    // Frase curta: janela um pouco mais apertada no máximo.
    private const float MinDurationSec = 0.22f;
    private const float MaxDurationSec = 1.10f;
    private const float MinPeak = 0.12f;

    private readonly IAudioEncoder _encoder;
    private readonly WakeTemplateStore _store;
    private readonly List<float[]> _pending = [];
    private bool _active;

    public WakeEnrollmentService(IAudioEncoder encoder, WakeTemplateStore store)
    {
        _encoder = encoder;
        _store = store;
    }

    public bool IsActive => _active;

    public int AcceptedCount => _pending.Count;

    public void Begin()
    {
        _pending.Clear();
        _active = true;
    }

    public void Cancel()
    {
        _pending.Clear();
        _active = false;
    }

    public EnrollmentSampleResult TryAddSample(ReadOnlySpan<byte> pcm16Mono)
    {
        if (!_active)
            return new EnrollmentSampleResult { Accepted = false, Error = "Matricula nao iniciada.", TargetCount = TargetSamples };

        var trimmed = WakeAudio.TrimSilence(pcm16Mono);
        var qc = ValidateQc(trimmed);
        if (qc is not null)
        {
            return new EnrollmentSampleResult
            {
                Accepted = false,
                Error = qc,
                AcceptedCount = _pending.Count,
                TargetCount = TargetSamples,
                ReadyToCommit = _pending.Count >= MinimumSamples
            };
        }

        var embedding = _encoder.Encode(trimmed);
        if (embedding.All(v => Math.Abs(v) < 1e-8f))
        {
            return new EnrollmentSampleResult
            {
                Accepted = false,
                Error = "Amostra sem sinal util. Tente de novo.",
                AcceptedCount = _pending.Count,
                TargetCount = TargetSamples
            };
        }

        // Anti-outlier: se já há templates, exigir similaridade mínima com a média parcial.
        if (_pending.Count >= 2)
        {
            var mean = Mean(_pending);
            var sim = MfccAudioEncoder.CosineSimilarity(embedding, mean);
            if (sim < 0.55f)
            {
                return new EnrollmentSampleResult
                {
                    Accepted = false,
                    Error = $"Amostra muito diferente das anteriores. Diga {Phrase} de novo.",
                    AcceptedCount = _pending.Count,
                    TargetCount = TargetSamples,
                    ReadyToCommit = _pending.Count >= MinimumSamples
                };
            }
        }

        _pending.Add(embedding);
        return new EnrollmentSampleResult
        {
            Accepted = true,
            AcceptedCount = _pending.Count,
            TargetCount = TargetSamples,
            ReadyToCommit = _pending.Count >= MinimumSamples
        };
    }

    public WakeProfile? Commit(float threshold = 0.85f)
    {
        if (_pending.Count < MinimumSamples)
            return null;

        var templates = _pending.Select(t => (float[])t.Clone()).ToList();
        var profile = new WakeProfile
        {
            Phrase = Phrase,
            Threshold = Math.Clamp(threshold, 0.75f, 0.95f),
            MeanEmbedding = Mean(templates),
            Templates = templates,
            CreatedUtc = DateTimeOffset.UtcNow
        };

        _store.Save(profile);
        _pending.Clear();
        _active = false;
        return profile;
    }

    /// <summary>QC sobre PCM já aparado (ou bruto — apará internamente).</summary>
    public static string? ValidateQc(ReadOnlySpan<byte> pcm16Mono)
    {
        // Idempotente se o caller já tiver aparado.
        var trimmed = WakeAudio.TrimSilence(pcm16Mono);
        var duration = trimmed.Length / (float)(WakeAudio.SampleRate * 2);
        if (duration < MinDurationSec)
            return $"Muito curto. Diga {Phrase} com calma.";
        if (duration > MaxDurationSec)
            return $"Muito longo. Diga so {Phrase}.";

        var features = WakeAudio.BuildEnvelopeFeatures(trimmed);
        if (features[1] < MinPeak)
            return "Volume baixo. Fale um pouco mais perto.";

        return null;
    }

    private static float[] Mean(IReadOnlyList<float[]> vectors)
    {
        if (vectors.Count == 0)
            return [];

        var dim = vectors[0].Length;
        var mean = new float[dim];
        foreach (var v in vectors)
        {
            for (var i = 0; i < dim; i++)
                mean[i] += v[i];
        }

        for (var i = 0; i < dim; i++)
            mean[i] /= vectors.Count;

        // Renormaliza para cosine estável.
        double sumSq = 0;
        foreach (var v in mean)
            sumSq += v * v;
        var norm = Math.Sqrt(sumSq);
        if (norm > 1e-12)
        {
            for (var i = 0; i < dim; i++)
                mean[i] = (float)(mean[i] / norm);
        }

        return mean;
    }
}
