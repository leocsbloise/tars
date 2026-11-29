using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.AI;

namespace Tars;

internal sealed class VoiceChannel : IInteractionChannel
{
    private const int Space = 0x20;
    private const int Escape = 0x1B;

    private readonly TarsSession _session;
    private readonly IAudioCapture _microphone;
    private readonly ISpeechToTextClient _speechToText;
    private readonly ITextToSpeechClient _textToSpeech;
    private readonly IAudioPlayback _speaker;
    private readonly VoiceConversationLoop _conversation;

    public VoiceChannel(
        TarsSession session,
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
        _conversation = new VoiceConversationLoop(microphone);
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        Console.WriteLine("Diga \"Tars\" (Gemini). Espaco = push-to-talk. Esc encerra.");

        while (!cancellationToken.IsCancellationRequested)
        {
            if (IsDown(Escape))
                break;

            if (IsDown(Space))
            {
                await RunPushToTalkAsync(cancellationToken);
                if (IsDown(Escape))
                    break;
                continue;
            }

            Console.WriteLine(_conversation.IsArmed ? "Armado para follow-up..." : "Aguardando fala...");

            using var watch = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var requireWake = !_conversation.IsArmed;
            var watchTask = _conversation.WaitForUtteranceAsync(watch.Token);

            while (!watchTask.IsCompleted && !cancellationToken.IsCancellationRequested)
            {
                if (IsDown(Escape))
                {
                    await watch.CancelAsync();
                    break;
                }

                if (IsDown(Space))
                {
                    await watch.CancelAsync();
                    break;
                }

                await Task.Delay(30, cancellationToken);
            }

            if (IsDown(Escape) || cancellationToken.IsCancellationRequested)
            {
                await watch.CancelAsync();
                try { await watchTask; }
                catch (OperationCanceledException) { }
                break;
            }

            if (IsDown(Space))
            {
                try { await watchTask; }
                catch (OperationCanceledException) { }
                continue;
            }

            Stream? audio = null;
            try
            {
                audio = await watchTask;
            }
            catch (OperationCanceledException)
            {
                continue;
            }

            if (audio is null)
                continue;

            await using (audio)
                await HandleUtteranceAsync(audio, requireWake, bypassWake: false, cancellationToken);
        }

        _conversation.Disarm();
    }

    private async Task RunPushToTalkAsync(CancellationToken cancellationToken)
    {
        _conversation.Disarm();

        Console.WriteLine("Ouvindo...");
        using var listening = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var capture = _microphone.CaptureUntilReleaseAsync(listening.Token);

        while (IsDown(Space) && !IsDown(Escape) && !cancellationToken.IsCancellationRequested && !capture.IsCompleted)
            await Task.Delay(30, cancellationToken);

        await listening.CancelAsync();
        await using var audio = await capture;

        if (IsDown(Escape) || cancellationToken.IsCancellationRequested)
            return;

        await HandleUtteranceAsync(audio, requireWake: false, bypassWake: true, cancellationToken);
    }

    private async Task HandleUtteranceAsync(
        Stream audio,
        bool requireWake,
        bool bypassWake,
        CancellationToken cancellationToken)
    {
        if (audio.Length < 1000)
        {
            Console.WriteLine("Nao entendi.");
            return;
        }

        Console.WriteLine("Reconhecendo (Gemini)...");
        var transcript = (await _speechToText.GetTextAsync(audio, cancellationToken: cancellationToken)).Text?.Trim();
        if (string.IsNullOrWhiteSpace(transcript))
        {
            Console.WriteLine("Nao entendi.");
            return;
        }

        if (!bypassWake && requireWake && !WakeGate.IsAddressedToTars(transcript))
        {
            Console.WriteLine($"(ignorado) {transcript}");
            return;
        }

        if (!bypassWake)
            transcript = WakeGate.StripWakePhrase(transcript);

        if (string.IsNullOrWhiteSpace(transcript))
        {
            Console.WriteLine("Nao entendi.");
            return;
        }

        Console.WriteLine($"Voce: {transcript}");
        Console.Write("Tars: ");

        var reply = new StringBuilder();
        await foreach (var chunk in _session.SendAsync(transcript, cancellationToken))
        {
            Console.Write(chunk);
            reply.Append(chunk);
        }

        Console.WriteLine();

        if (reply.Length == 0)
            return;

        var spoken = await _textToSpeech.GetAudioAsync(reply.ToString(), cancellationToken: cancellationToken);
        var audioContent = spoken.Contents.OfType<DataContent>().FirstOrDefault();
        if (audioContent?.Data is { Length: > 0 } data)
        {
            await using var playback = new MemoryStream(data.ToArray());
            await _speaker.PlayAsync(playback, cancellationToken);
        }

        _conversation.Arm();
        Console.WriteLine();
    }

    private static bool IsDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}
