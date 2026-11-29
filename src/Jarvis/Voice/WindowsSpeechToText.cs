using System.Speech.Recognition;
using Microsoft.Extensions.AI;

namespace Jarvis;

internal sealed class WindowsSpeechToText : ISpeechToTextClient
{
    public Task<SpeechToTextResponse> GetTextAsync(
        Stream audioSpeechStream,
        SpeechToTextOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audioSpeechStream);
        return Task.Run(() => Recognize(audioSpeechStream), cancellationToken);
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

        if (serviceType == typeof(WindowsSpeechToText))
            return this;

        if (serviceType == typeof(SpeechToTextClientMetadata))
            return new SpeechToTextClientMetadata("windows-speech", providerUri: null, "desktop");

        return null;
    }

    private static SpeechToTextResponse Recognize(Stream audio)
    {
        audio.Position = 0;
        using var engine = CreateEngine();
        engine.LoadGrammar(new DictationGrammar());
        engine.SetInputToWaveStream(audio);

        var result = engine.Recognize();
        return new SpeechToTextResponse(result?.Text ?? "");
    }

    private static SpeechRecognitionEngine CreateEngine()
    {
        var recognizers = SpeechRecognitionEngine.InstalledRecognizers();
        var portuguese = recognizers.FirstOrDefault(recognizer =>
            recognizer.Culture.Name.StartsWith("pt", StringComparison.OrdinalIgnoreCase));

        if (portuguese is not null)
            return new SpeechRecognitionEngine(portuguese);

        if (recognizers.Count > 0)
            return new SpeechRecognitionEngine(recognizers[0]);

        throw new InvalidOperationException(
            "Nenhum reconhecedor de fala do Windows esta instalado. Instale um pacote de idioma de fala em Configuracoes > Hora e idioma > Fala.");
    }
}
