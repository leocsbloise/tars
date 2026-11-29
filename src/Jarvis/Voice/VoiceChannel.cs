using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.AI;

namespace Jarvis;

internal sealed class VoiceChannel : IInteractionChannel
{
    private const int Space = 0x20;
    private const int Escape = 0x1B;

    private readonly JarvisSession _session;
    private readonly IAudioCapture _microphone;
    private readonly ISpeechToTextClient _speechToText;
    private readonly ITextToSpeechClient _textToSpeech;
    private readonly IAudioPlayback _speaker;

    public VoiceChannel(
        JarvisSession session,
        IAudioCapture microphone,
        ISpeechToTextClient speechToText,
        ITextToSpeechClient textToSpeech,
        IAudioPlayback speaker)
    {
        _session = session;
        _microphone = microphone;
        _speechToText = speechToText;
        _textToSpeech = textToSpeech;
        _speaker = speaker;
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        Console.WriteLine("Segure espaco para falar. Esc encerra.");

        while (!cancellationToken.IsCancellationRequested)
        {
            if (IsDown(Escape))
                break;

            if (!IsDown(Space))
            {
                await Task.Delay(30, cancellationToken);
                continue;
            }

            Console.WriteLine("Ouvindo...");
            using var listening = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var capture = _microphone.CaptureUntilReleaseAsync(listening.Token);

            while (IsDown(Space) && !IsDown(Escape) && !cancellationToken.IsCancellationRequested)
                await Task.Delay(30, cancellationToken);

            var leave = IsDown(Escape);
            await listening.CancelAsync();
            await using var audio = await capture;

            if (leave || cancellationToken.IsCancellationRequested)
                break;

            if (audio.Length < 1000)
            {
                Console.WriteLine("Nao entendi.");
                continue;
            }

            Console.WriteLine("Reconhecendo...");
            var transcript = (await _speechToText.GetTextAsync(audio, cancellationToken: cancellationToken)).Text?.Trim();
            if (string.IsNullOrWhiteSpace(transcript))
            {
                Console.WriteLine("Nao entendi.");
                continue;
            }

            Console.WriteLine($"Voce: {transcript}");
            Console.Write("Jarvis: ");

            var reply = new StringBuilder();
            await foreach (var chunk in _session.SendAsync(transcript, cancellationToken))
            {
                Console.Write(chunk);
                reply.Append(chunk);
            }

            Console.WriteLine();

            if (reply.Length == 0)
                continue;

            var spoken = await _textToSpeech.GetAudioAsync(reply.ToString(), cancellationToken: cancellationToken);
            var audioContent = spoken.Contents.OfType<DataContent>().FirstOrDefault();
            if (audioContent?.Data is { Length: > 0 } data)
            {
                await using var playback = new MemoryStream(data.ToArray());
                await _speaker.PlayAsync(playback, cancellationToken);
            }

            Console.WriteLine();
        }
    }

    private static bool IsDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}
