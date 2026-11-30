using Microsoft.Extensions.Configuration;

namespace Tars.Voice.Dsp;

internal static class AudioPreprocessorFactory
{
    public static IAudioPreprocessor Create(IConfiguration configuration, MicGateCalibration? calibration)
    {
        var denoise = configuration.GetValue("Audio:Denoise", true);
        var useRnnoise = configuration.GetValue("Audio:Rnnoise", true);
        var highPassHz = configuration.GetValue("Audio:HighPassHz", 90f);

        if (!denoise)
        {
            Console.WriteLine("Audio denoise: desligado (Audio:Denoise=false).");
            return new PassthroughAudioPreprocessor();
        }

        var open = calibration?.GateOpen ?? 0.08f;
        var close = calibration?.GateClose ?? 0.04f;
        var hold = calibration?.HoldMs ?? 100;

        var stage1 = new HighPassGatePreprocessor(highPassHz, open, close, hold);
        RnnoisePreprocessor? rnnoise = null;
        if (useRnnoise)
        {
            rnnoise = RnnoisePreprocessor.TryCreate();
            Console.WriteLine(rnnoise is null
                ? "Audio denoise: high-pass+gate (RNNoise DLL ausente)."
                : "Audio denoise: high-pass+gate+RNNoise.");
        }
        else
        {
            Console.WriteLine("Audio denoise: high-pass+gate (RNNoise desligado na config).");
        }

        return new CompositeAudioPreprocessor(stage1, rnnoise);
    }
}

internal sealed class PassthroughAudioPreprocessor : IAudioPreprocessor
{
    public float GateOpen => 0.08f;
    public float GateClose => 0.04f;
    public bool RnnoiseActive => false;

    public void ApplyGateThresholds(float open, float close)
    {
    }

    public void Process(Span<short> pcm, int sampleRate)
    {
    }

    public void ProcessHighPassOnly(Span<short> pcm, int sampleRate)
    {
    }

    public void Dispose()
    {
    }
}
