using System.Text.Json;
using Microsoft.Extensions.AI;
using NAudio.Wave;

namespace Tars;

internal sealed class ElevenSpeechSynthesizer : ITextToSpeechClient
{
    // Flash v2.5: barato/rápido e aceita language_code (multilingual_v2 ignora).
    private const string DefaultModelId = "eleven_flash_v2_5";
    private const string DefaultLanguageCode = "pt";
    private const string DefaultMaleVoiceId = "pNInz6obpgDQGcFmaJgB";
    private const int SampleRate = 22050;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _http;
    private readonly string _voiceId;
    private readonly string _modelId;
    private readonly string _languageCode;

    private ElevenSpeechSynthesizer(HttpClient http, string voiceId, string modelId, string languageCode)
    {
        _http = http;
        _voiceId = voiceId;
        _modelId = modelId;
        _languageCode = languageCode;
        Console.WriteLine($"TTS ElevenLabs: model={_modelId} voice={_voiceId} language={_languageCode}");
    }

    public string VoiceId => _voiceId;
    public string ModelId => _modelId;
    public string LanguageCode => _languageCode;

    public static async Task<ElevenSpeechSynthesizer> CreateAsync(
        HttpClient http,
        string? voiceId,
        string? modelId = null,
        string? languageCode = null,
        CancellationToken cancellationToken = default)
    {
        var model = string.IsNullOrWhiteSpace(modelId) ? DefaultModelId : modelId.Trim();
        var language = string.IsNullOrWhiteSpace(languageCode) ? DefaultLanguageCode : languageCode.Trim();

        if (!string.IsNullOrWhiteSpace(voiceId))
            return new ElevenSpeechSynthesizer(http, voiceId, model, language);

        try
        {
            return new ElevenSpeechSynthesizer(
                http,
                await ResolveMaleVoiceIdAsync(http, cancellationToken),
                model,
                language);
        }
        catch (InvalidOperationException)
        {
            return new ElevenSpeechSynthesizer(http, DefaultMaleVoiceId, model, language);
        }
    }

    public async Task<TextToSpeechResponse> GetAudioAsync(
        string text,
        TextToSpeechOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);

        var payload = new Dictionary<string, object?>
        {
            ["text"] = text,
            ["model_id"] = _modelId,
            ["apply_text_normalization"] = "auto"
        };

        // language_code força PT no Flash/Turbo v2.5 — sem isso, acentos/tom saem errados.
        if (SupportsLanguageCode(_modelId) && !string.IsNullOrWhiteSpace(_languageCode))
            payload["language_code"] = _languageCode;

        using var body = new StringContent(
            JsonSerializer.Serialize(payload, JsonOptions),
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
            return new TextToSpeechClientMetadata("elevenlabs", new Uri("https://api.elevenlabs.io"), _modelId);

        return null;
    }

    private static bool SupportsLanguageCode(string modelId)
    {
        // Multilingual v2 não aceita language_code; Flash/Turbo v2.5 e modelos novos sim.
        if (modelId.Contains("multilingual_v2", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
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
