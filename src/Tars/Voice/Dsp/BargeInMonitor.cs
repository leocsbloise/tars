using Tars.Voice.Wake;

namespace Tars.Voice.Dsp;

/// <summary>
/// VAD local sobre PCM já denoisado (MicFrameSource + IAudioPreprocessor).
/// Sem ElevenLabs — só energia + histerese + grace anti-eco.
/// </summary>
internal sealed class BargeInMonitor
{
    private readonly IAudioPreprocessor _preprocessor;
    private readonly BargeInOptions _options;

    public BargeInMonitor(IAudioPreprocessor preprocessor, BargeInOptions options)
    {
        _preprocessor = preprocessor;
        _options = options;
    }

    public async Task<bool> WaitForBargeAsync(
        string? deviceId,
        Action<float>? onLevel,
        CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return false;
        }

        var (open, close) = _options.ResolveThresholds(_preprocessor.GateOpen, _preprocessor.GateClose);
        var grace = TimeSpan.FromMilliseconds(Math.Clamp(_options.GraceMs, 50, 2000));
        var minSpeech = TimeSpan.FromMilliseconds(Math.Clamp(_options.MinSpeechMs, 50, 1000));

        await using var frames = new MicFrameSource(deviceId, _preprocessor) { OnLevel = onLevel };
        var buffer = new byte[640]; // 20 ms @ 16 kHz mono PCM16
        var started = DateTime.UtcNow;
        var speechStarted = DateTime.MinValue;
        var above = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            var ok = await frames.TryReadAsync(buffer, cancellationToken);
            if (!ok)
            {
                await Task.Delay(10, cancellationToken);
                continue;
            }

            var elapsed = DateTime.UtcNow - started;
            if (elapsed < grace)
                continue;

            // Nível já publicado via MicFrameSource.OnLevel (PCM denoisado).
            var level = AudioLevel.FromPcm16(buffer);

            if (!above)
            {
                if (level >= open)
                {
                    above = true;
                    speechStarted = DateTime.UtcNow;
                }

                continue;
            }

            if (level < close)
            {
                above = false;
                speechStarted = DateTime.MinValue;
                continue;
            }

            if (DateTime.UtcNow - speechStarted >= minSpeech)
                return true;
        }

        return false;
    }
}
