namespace Tars;

/// <summary>Áudios de onboarding empacotados por VoiceId (sem chamada TTS).</summary>
internal sealed class OnboardingSpeechBank
{
    private readonly string _root;
    private readonly string _voiceId;

    public OnboardingSpeechBank(string voiceId, string? assetsRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceId);
        _voiceId = voiceId.Trim();
        _root = assetsRoot ?? Path.Combine(AppContext.BaseDirectory, "Assets", "OnboardingTts");
    }

    public string VoiceId => _voiceId;

    public string Root => _root;

    public string PathFor(OnboardingLine line) =>
        Path.Combine(_root, _voiceId, $"{line.Id}.wav");

    public bool Exists(OnboardingLine line) => File.Exists(PathFor(line));

    public Stream Open(OnboardingLine line)
    {
        var path = PathFor(line);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"Artefato de onboarding ausente para voz '{_voiceId}', linha '{line.Id}'. " +
                "Gere com: dotnet run --project src/Tars -- --generate-onboarding-tts",
                path);
        }

        return File.OpenRead(path);
    }

    public IReadOnlyList<OnboardingLine> MissingLines() =>
        OnboardingLine.All.Where(line => !Exists(line)).ToArray();
}
