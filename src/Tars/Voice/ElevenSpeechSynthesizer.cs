using System.Text.Json;
using Microsoft.Extensions.AI;
using NAudio.Wave;

namespace Tars;

internal sealed class ElevenSpeechSynthesizer : ITextToSpeechClient
{
    private const string ModelId = "eleven_flash_v2_5";
    private const string DefaultMaleVoiceId = "pNInz6obpgDQGcFmaJgB";
    private const int SampleRate = 22050;

    private readonly HttpClient _http;
    private readonly string _voiceId;

    private ElevenSpeechSynthesizer(HttpClient http, string voiceId)
    {
        _http = http;
        _voiceId = voiceId;
    }

    public static async Task<ElevenSpeechSynthesizer> CreateAsync(
        HttpClient http,
        string? voiceId,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(voiceId))
            return new ElevenSpeechSynthesizer(http, voiceId);

        try
        {
            return new ElevenSpeechSynthesizer(http, await ResolveMaleVoiceIdAsync(http, cancellationToken));
        }
        catch (InvalidOperationException)
        {
            return new ElevenSpeechSynthesizer(http, DefaultMaleVoiceId);
        }
    }

    public async Task<TextToSpeechResponse> GetAudioAsync(
        string text,
        TextToSpeechOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);

        using var body = new StringContent(
            JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["text"] = text,
                ["model_id"] = ModelId
            }),
            System.Text.Encoding.UTF8,
            "application/json");

        using var response = await _http.PostAsync(
            $"https://api.elevenlabs.io/v1/text-to-speech/{Uri.EscapeDataString(_voiceId)}?output_format=pcm_22050",
            body,
            cancellationToken);
        await ElevenLabsHttp.EnsureSuccessAsync(response, cancellationToken);

        var pcm = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        return new TextToSpeechResponse([new DataContent(WrapPcm(pcm), "audio/wav")]);
    }

    public async IAsyncEnumerable<TextToSpeechResponseUpdate> GetStreamingAudioAsync(
        string text,
        TextToSpeechOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetAudioAsync(text, options, cancellationToken);
        foreach (var update in response.ToTextToSpeechResponseUpdates())
            yield return update;
    }

    public void Dispose()
    {
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        if (serviceKey is not null)
            return null;

        if (serviceType == typeof(ElevenSpeechSynthesizer))
            return this;

        if (serviceType == typeof(TextToSpeechClientMetadata))
            return new TextToSpeechClientMetadata("elevenlabs", new Uri("https://api.elevenlabs.io"), ModelId);

        return null;
    }

    private static async Task<string> ResolveMaleVoiceIdAsync(HttpClient http, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync("https://api.elevenlabs.io/v1/voices", cancellationToken);
        var body = await ElevenLabsHttp.ReadSuccessAsync(response, cancellationToken);
        using var document = JsonDocument.Parse(body);

        if (!document.RootElement.TryGetProperty("voices", out var voices) || voices.GetArrayLength() == 0)
            throw new InvalidOperationException("Nenhuma voz do ElevenLabs esta disponivel na conta.");

        JsonElement? premadeMale = null;
        JsonElement? anyMale = null;
        foreach (var voice in voices.EnumerateArray())
        {
            if (!IsMale(voice))
                continue;

            anyMale ??= voice;
            if (IsPremade(voice))
            {
                premadeMale = voice;
                break;
            }
        }

        var chosen = premadeMale ?? anyMale;
        if (chosen is null || !chosen.Value.TryGetProperty("voice_id", out var id))
            throw new InvalidOperationException("Nenhuma voz masculina do ElevenLabs esta disponivel na conta. Defina ElevenLabs:VoiceId.");

        return id.GetString()
            ?? throw new InvalidOperationException("A voz escolhida do ElevenLabs nao tem identificador.");
    }

    private static bool IsMale(JsonElement voice)
    {
        if (!voice.TryGetProperty("labels", out var labels) || labels.ValueKind != JsonValueKind.Object)
            return false;

        return labels.TryGetProperty("gender", out var gender)
            && string.Equals(gender.GetString(), "male", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPremade(JsonElement voice)
    {
        return voice.TryGetProperty("category", out var category)
            && string.Equals(category.GetString(), "premade", StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] WrapPcm(byte[] pcm)
    {
        var destination = new MemoryStream();
        using (var writer = new WaveFileWriter(destination, new WaveFormat(SampleRate, 16, 1)))
            writer.Write(pcm, 0, pcm.Length);

        return destination.ToArray();
    }
}
