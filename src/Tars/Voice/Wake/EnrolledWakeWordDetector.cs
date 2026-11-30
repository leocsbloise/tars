namespace Tars.Voice.Wake;

/// <summary>Wake por similaridade com templates matriculados do usuario (Tars).</summary>
internal sealed class EnrolledWakeWordDetector : IWakeWordDetector
{
    private static readonly TimeSpan Cooldown = TimeSpan.FromMilliseconds(1500);

    private readonly IAudioEncoder _encoder;
    private readonly WakeTemplateStore _store;
    private DateTime _cooldownUntil = DateTime.MinValue;

    public EnrolledWakeWordDetector(IAudioEncoder encoder, WakeTemplateStore store)
    {
        _encoder = encoder;
        _store = store;
    }

    public WakeEngineKind Kind => WakeEngineKind.Enrolled;

    public async Task WaitForWakeAsync(IAudioFrameSource source, CancellationToken cancellationToken)
    {
        var profile = _store.Load();
        if (profile is null || profile.Templates.Count == 0)
        {
            Console.WriteLine($"Wake enrolled: sem matricula. Abra configs e matricule {WakeEnrollmentService.Phrase}.");
            // Espera cancelamento em vez de busy-loop quente.
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }

            return;
        }

        var frame = new byte[WakeAudio.FrameBytes];
        var pcm = new MemoryStream();
        var recording = false;
        var silence = System.Diagnostics.Stopwatch.StartNew();

        while (!cancellationToken.IsCancellationRequested)
        {
            // Recarrega se matrícula mudou em runtime.
            profile = _store.Load() ?? profile;
            if (profile.Templates.Count == 0)
            {
                await Task.Delay(200, cancellationToken);
                continue;
            }

            if (!await source.TryReadAsync(frame, cancellationToken))
                break;

            var level = AudioLevel.FromPcm16(frame);
            if (!recording)
            {
                if (level < WakeAudio.SpeechThreshold || DateTime.UtcNow < _cooldownUntil)
                    continue;

                recording = true;
                pcm.SetLength(0);
                silence.Restart();
            }

            pcm.Write(frame);

            if (level >= WakeAudio.SilenceThreshold)
            {
                silence.Restart();
                continue;
            }

            var durationSec = pcm.Length / (float)(WakeAudio.SampleRate * 2);
            if (durationSec < 0.35f || silence.Elapsed < TimeSpan.FromMilliseconds(350))
                continue;

            var bytes = pcm.ToArray();
            recording = false;
            pcm.SetLength(0);

            if (durationSec > 1.5f)
            {
                Console.WriteLine($"Wake enrolled: enunciado longo ({durationSec:F2}s) ignorado.");
                continue;
            }

            var trimmed = WakeAudio.TrimSilence(bytes);
            if (WakeEnrollmentService.ValidateQc(trimmed) is not null)
                continue;

            var embedding = _encoder.Encode(trimmed);
            var score = Score(embedding, profile);
            if (score < profile.Threshold)
            {
                if (score > profile.Threshold - 0.12f)
                    Console.WriteLine($"Wake enrolled: score {score:F2} < {profile.Threshold:F2}");
                continue;
            }

            Console.WriteLine($"Wake enrolled: hit score={score:F2}");
            _cooldownUntil = DateTime.UtcNow + Cooldown;
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private static float Score(float[] embedding, WakeProfile profile)
    {
        var best = MfccAudioEncoder.CosineSimilarity(embedding, profile.MeanEmbedding);
        foreach (var template in profile.Templates)
            best = Math.Max(best, MfccAudioEncoder.CosineSimilarity(embedding, template));
        return best;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
