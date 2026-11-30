using Microsoft.Extensions.Configuration;

namespace Tars.Voice.Dsp;

internal sealed class BargeInOptions
{
    public bool Enabled { get; init; } = true;
    public int GraceMs { get; init; } = 300;
    public int MinSpeechMs { get; init; } = 150;
    public float OpenFactor { get; init; } = 1.8f;

    public static BargeInOptions FromConfiguration(IConfiguration configuration) => new()
    {
        Enabled = configuration.GetValue("Audio:BargeIn", true),
        GraceMs = configuration.GetValue("Audio:BargeGraceMs", 300),
        MinSpeechMs = configuration.GetValue("Audio:BargeMinSpeechMs", 150),
        OpenFactor = configuration.GetValue("Audio:BargeOpenFactor", 1.8f)
    };

    public (float Open, float Close) ResolveThresholds(float gateOpen, float gateClose)
    {
        var open = Math.Clamp(Math.Max(gateOpen * OpenFactor, gateOpen + 0.04f), 0.05f, 0.95f);
        var close = Math.Clamp(Math.Max(gateClose * 1.3f, open * 0.55f), 0.02f, open - 0.01f);
        return (open, close);
    }
}
