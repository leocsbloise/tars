using NAudio.CoreAudioApi;
using NAudio.Wave;
using Tars.Protocol;

namespace Tars.Voice.Dsp;

/// <summary>Calibra limiares do gate: silêncio → fala → salva perfil.</summary>
internal sealed class MicGateCalibrationRunner
{
    private static readonly WaveFormat Format = new(16000, 16, 1);
    private static readonly TimeSpan StepDuration = TimeSpan.FromSeconds(2.5);

    private readonly IAudioPreprocessor _preprocessor;
    private readonly Func<WireMessage, CancellationToken, Task> _send;
    private readonly Action<float> _onLevel;
    private readonly string? _deviceId;

    public MicGateCalibrationRunner(
        IAudioPreprocessor preprocessor,
        Func<WireMessage, CancellationToken, Task> send,
        Action<float> onLevel,
        string? deviceId)
    {
        _preprocessor = preprocessor;
        _send = send;
        _onLevel = onLevel;
        _deviceId = deviceId;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await ProgressAsync(
            WireMicCalibrateStep.Silence,
            0f,
            "Passo 1 de 2 — Silêncio",
            "Fique em silêncio… medindo o ruído de fundo.",
            cancellationToken);

        var noiseLevels = await CaptureLevelsAsync(
            WireMicCalibrateStep.Silence,
            "Passo 1 de 2 — Silêncio",
            "Fique em silêncio… medindo o ruído de fundo.",
            cancellationToken);

        if (noiseLevels.Count < 8)
        {
            await FailAsync("Não consegui medir o silêncio. Verifique o microfone.", cancellationToken);
            return;
        }

        await ProgressAsync(
            WireMicCalibrateStep.Speech,
            0f,
            "Passo 2 de 2 — Fale",
            "Fale normalmente: um, dois, três.",
            cancellationToken);

        var speechLevels = await CaptureLevelsAsync(
            WireMicCalibrateStep.Speech,
            "Passo 2 de 2 — Fale",
            "Fale normalmente: um, dois, três.",
            cancellationToken);

        if (speechLevels.Count < 8)
        {
            await FailAsync("Não detectei fala suficiente. Tente de novo.", cancellationToken);
            return;
        }

        noiseLevels.Sort();
        speechLevels.Sort();
        var noisePeak = Percentile(noiseLevels, 0.90f);
        var noiseFloor = Percentile(noiseLevels, 0.50f);
        var speechMedian = Percentile(speechLevels, 0.50f);

        if (speechMedian < noisePeak * 1.35f || speechMedian < 0.04f)
        {
            await FailAsync("Ambiente muito ruidoso ou fala baixa demais — tente de novo.", cancellationToken);
            return;
        }

        var gateClose = Math.Clamp(Math.Max(noiseFloor * 1.2f, noisePeak * 0.85f), 0.01f, 0.45f);
        var gateOpen = Math.Clamp(
            Math.Max(gateClose * 1.6f, Math.Min(noisePeak * 2.5f, speechMedian * 0.45f)),
            gateClose + 0.01f,
            0.85f);

        var profile = new MicGateCalibration
        {
            GateOpen = gateOpen,
            GateClose = gateClose,
            HoldMs = 100,
            NoisePeak = noisePeak,
            SpeechMedian = speechMedian,
            CalibratedAt = DateTimeOffset.UtcNow
        };

        MicGateCalibrationStore.Save(profile);
        _preprocessor.ApplyGateThresholds(gateOpen, gateClose);

        await ProgressAsync(
            WireMicCalibrateStep.Done,
            1f,
            "Calibração salva",
            $"Pronto. Ruído de fundo {(noisePeak < 0.05f ? "baixo" : "moderado")}. Limiares atualizados.",
            cancellationToken);
    }

    private async Task<List<float>> CaptureLevelsAsync(
        string step,
        string title,
        string hint,
        CancellationToken cancellationToken)
    {
        var levels = new List<float>(128);
        var started = DateTime.UtcNow;
        var levelClock = System.Diagnostics.Stopwatch.StartNew();

        using var device = AudioDevices.ResolveCapture(_deviceId);
        var builder = new WasapiRecorderBuilder().WithFormat(Format);
        if (device is not null)
            builder = builder.WithDevice(device);

        using var recorder = builder.Build();
        await foreach (var buffer in recorder.CaptureAsync(cancellationToken))
        {
            var raw = buffer.Data.Span;
            var copy = raw.ToArray();
            if (copy.Length >= 2)
            {
                var pcm = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(copy.AsSpan());
                _preprocessor.ProcessHighPassOnly(pcm, Format.SampleRate);
            }

            var level = AudioLevel.FromPcm16(copy);
            levels.Add(level);
            if (levelClock.ElapsedMilliseconds >= 33)
            {
                _onLevel(level);
                levelClock.Restart();
            }

            var elapsed = DateTime.UtcNow - started;
            var progress = (float)Math.Clamp(elapsed.TotalMilliseconds / StepDuration.TotalMilliseconds, 0, 1);
            await ProgressAsync(step, progress, title, hint, cancellationToken);

            if (elapsed >= StepDuration)
                break;
        }

        return levels;
    }

    private Task ProgressAsync(string step, float progress, string title, string hint, CancellationToken cancellationToken) =>
        _send(new WireMessage
        {
            Type = WireMessageType.MicCalibrateProgress,
            State = step,
            Value = progress,
            Text = title,
            Message = hint
        }, cancellationToken);

    private Task FailAsync(string reason, CancellationToken cancellationToken) =>
        ProgressAsync(WireMicCalibrateStep.Failed, 1f, "Calibração falhou", reason, cancellationToken);

    private static float Percentile(List<float> sorted, float p)
    {
        if (sorted.Count == 0)
            return 0;
        var idx = (int)Math.Clamp(MathF.Round((sorted.Count - 1) * p), 0, sorted.Count - 1);
        return sorted[idx];
    }
}
