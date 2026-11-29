using System.Globalization;
using System.Speech.Synthesis;
using Microsoft.Extensions.AI;

namespace Jarvis;

internal sealed class WindowsSpeechSynthesizer : ITextToSpeechClient
{
    public Task<TextToSpeechResponse> GetAudioAsync(
        string text,
        TextToSpeechOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Task.Run(() => Speak(text), cancellationToken);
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

        if (serviceType == typeof(WindowsSpeechSynthesizer))
            return this;

        if (serviceType == typeof(TextToSpeechClientMetadata))
            return new TextToSpeechClientMetadata("windows-speech", providerUri: null, "desktop");

        return null;
    }

    private static TextToSpeechResponse Speak(string text)
    {
        using var synthesizer = new SpeechSynthesizer();
        try
        {
            synthesizer.SelectVoiceByHints(VoiceGender.NotSet, VoiceAge.NotSet, 0, new CultureInfo("pt-BR"));
        }
        catch (InvalidOperationException)
        {
        }

        using var stream = new MemoryStream();
        synthesizer.SetOutputToWaveStream(stream);
        synthesizer.Speak(text);

        return new TextToSpeechResponse([new DataContent(stream.ToArray(), "audio/wav")]);
    }
}
