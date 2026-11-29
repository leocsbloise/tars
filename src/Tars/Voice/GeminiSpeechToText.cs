using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;

namespace Tars;

internal sealed class GeminiSpeechToText : ISpeechToTextClient
{
    private const string ModelId = "gemini-3.5-transcribe";
    private static readonly Uri BaseUri = new("https://generativelanguage.googleapis.com/");

    private readonly HttpClient _http;
    private readonly string _apiKey;

    public GeminiSpeechToText(HttpClient http, string apiKey)
    {
        _http = http;
        _apiKey = apiKey;
    }

    public async Task<SpeechToTextResponse> GetTextAsync(
        Stream audioSpeechStream,
        SpeechToTextOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audioSpeechStream);
        audioSpeechStream.Position = 0;

        using var memory = new MemoryStream();
        await audioSpeechStream.CopyToAsync(memory, cancellationToken);
        var wav = memory.ToArray();
        if (wav.Length < 1000)
            return new SpeechToTextResponse("");

        var payload = new InteractionsRequest
        {
            Model = ModelId,
            Input =
            [
                new InteractionInput
                {
                    Type = "audio",
                    MimeType = "audio/wav",
                    Data = Convert.ToBase64String(wav)
                }
            ],
            GenerationConfig = new GenerationConfig
            {
                TranscriptionConfig = new TranscriptionConfig
                {
                    LanguageCodes = ["pt-BR", "en-US"],
                    CustomVocabulary = ["Tars", "Leonardo"],
                    Mode = "smart"
                }
            }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "v1beta/interactions");
        request.Headers.TryAddWithoutValidation("x-goog-api-key", _apiKey);
        request.Content = JsonContent.Create(payload, options: JsonOptions);

        using var response = await _http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var message = FormatError((int)response.StatusCode, body);
            Console.Error.WriteLine(message);
            throw new InvalidOperationException(message);
        }

        var text = ExtractInteractionText(body);
        if (string.IsNullOrWhiteSpace(text))
            Console.WriteLine("Gemini STT: transcript vazio.");

        return new SpeechToTextResponse(text);
    }

    public async IAsyncEnumerable<SpeechToTextResponseUpdate> GetStreamingTextAsync(
        Stream audioSpeechStream,
        SpeechToTextOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetTextAsync(audioSpeechStream, options, cancellationToken);
        foreach (var update in response.ToSpeechToTextResponseUpdates())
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

        if (serviceType == typeof(GeminiSpeechToText))
            return this;

        if (serviceType == typeof(SpeechToTextClientMetadata))
            return new SpeechToTextClientMetadata("gemini", BaseUri, ModelId);

        return null;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    private static string ExtractInteractionText(string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        if (root.TryGetProperty("outputs", out var outputs))
        {
            var fromOutputs = ReadTextParts(outputs);
            if (!string.IsNullOrWhiteSpace(fromOutputs))
                return fromOutputs;
        }

        if (root.TryGetProperty("steps", out var steps))
        {
            foreach (var step in steps.EnumerateArray())
            {
                if (!step.TryGetProperty("content", out var content))
                    continue;

                var text = ReadTextParts(content);
                if (!string.IsNullOrWhiteSpace(text))
                    return text;
            }
        }

        if (root.TryGetProperty("output_text", out var outputText))
            return outputText.GetString()?.Trim() ?? "";

        return "";
    }

    private static string ReadTextParts(JsonElement parts)
    {
        if (parts.ValueKind != JsonValueKind.Array)
            return "";

        var builder = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.ValueKind == JsonValueKind.String)
            {
                builder.Append(part.GetString());
                continue;
            }

            if (part.TryGetProperty("text", out var text))
                builder.Append(text.GetString());
        }

        return builder.ToString().Trim();
    }

    private static string FormatError(int statusCode, string body)
    {
        if (statusCode == 429 ||
            body.Contains("Rate limit exceeded", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("too_many_requests", StringComparison.OrdinalIgnoreCase))
        {
            return "Cota gratuita do Gemini Transcribe esgotada (limite diario). Tente mais tarde ou aumente o plano em https://ai.dev/rate-limit.";
        }

        if (body.Length <= 600)
            return $"Gemini STT falhou ({statusCode}): {body}";

        return $"Gemini STT falhou ({statusCode}): {body[..600]}...";
    }

    private sealed class InteractionsRequest
    {
        public string Model { get; set; } = ModelId;
        public InteractionInput[] Input { get; set; } = [];
        public GenerationConfig? GenerationConfig { get; set; }
    }

    private sealed class InteractionInput
    {
        public string Type { get; set; } = "audio";
        public string? MimeType { get; set; }
        public string? Data { get; set; }
    }

    private sealed class GenerationConfig
    {
        public TranscriptionConfig? TranscriptionConfig { get; set; }
    }

    private sealed class TranscriptionConfig
    {
        public string[]? LanguageCodes { get; set; }
        public string[]? CustomVocabulary { get; set; }
        public object? Mode { get; set; }
    }
}
