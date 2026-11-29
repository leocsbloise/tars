using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Tars;

/// <summary>STT ativo via ElevenLabs Scribe (pt), após wake local.</summary>
internal sealed class ElevenSpeechToText : ISpeechToTextClient
{
    private const string ModelId = "scribe_v2";
    private static readonly Uri BaseUri = new("https://api.elevenlabs.io/");

    private readonly HttpClient _http;

    public ElevenSpeechToText(HttpClient http)
    {
        _http = http;
    }

    public async Task<SpeechToTextResponse> GetTextAsync(
        Stream audioSpeechStream,
        SpeechToTextOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audioSpeechStream);
        if (audioSpeechStream.CanSeek)
            audioSpeechStream.Position = 0;

        await using var memory = new MemoryStream();
        await audioSpeechStream.CopyToAsync(memory, cancellationToken);
        if (memory.Length < 1000)
            return new SpeechToTextResponse("");

        memory.Position = 0;
        using var content = new MultipartFormDataContent();
        var streamContent = new StreamContent(memory);
        streamContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        content.Add(streamContent, "file", "utterance.wav");
        content.Add(new StringContent(ModelId), "model_id");
        content.Add(new StringContent("pt"), "language_code");
        content.Add(new StringContent("false"), "tag_audio_events");

        using var response = await _http.PostAsync(
            "https://api.elevenlabs.io/v1/speech-to-text",
            content,
            cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var message = $"ElevenLabs STT falhou ({(int)response.StatusCode}): {(body.Length <= 600 ? body : body[..600] + "...")}";
            Console.Error.WriteLine(message);
            throw new InvalidOperationException(message);
        }

        using var document = JsonDocument.Parse(body);
        var text = document.RootElement.TryGetProperty("text", out var textProp)
            ? textProp.GetString()?.Trim() ?? ""
            : "";

        if (string.IsNullOrWhiteSpace(text))
            Console.WriteLine("ElevenLabs STT: transcript vazio.");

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

        if (serviceType == typeof(ElevenSpeechToText))
            return this;

        if (serviceType == typeof(SpeechToTextClientMetadata))
            return new SpeechToTextClientMetadata("elevenlabs", BaseUri, ModelId);

        return null;
    }
}
