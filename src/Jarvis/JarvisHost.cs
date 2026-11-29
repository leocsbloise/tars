using System.Text;
using Jarvis.Protocol;
using Microsoft.Extensions.AI;

namespace Jarvis;

internal sealed class JarvisHost
{
    private readonly JarvisSession _session;
    private readonly IAudioCapture _microphone;
    private readonly ISpeechToTextClient _speechToText;
    private readonly ITextToSpeechClient _textToSpeech;
    private readonly IAudioPlayback _speaker;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private Stream? _connection;
    private CancellationTokenSource? _turn;
    private CancellationTokenSource? _capture;
    private long _lastLevelAt;
    private int _generation;

    public JarvisHost(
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
        Console.WriteLine($"Host ouvindo em \\\\.\\pipe\\{JarvisPipe.Name}");

        while (!cancellationToken.IsCancellationRequested)
        {
            await using var server = new System.IO.Pipes.NamedPipeServerStream(
                JarvisPipe.Name,
                System.IO.Pipes.PipeDirection.InOut,
                1,
                System.IO.Pipes.PipeTransmissionMode.Byte,
                System.IO.Pipes.PipeOptions.Asynchronous);

            await server.WaitForConnectionAsync(cancellationToken);
            _connection = server;

            try
            {
                await SendAsync(State(WireState.Idle), cancellationToken);

                while (server.IsConnected && !cancellationToken.IsCancellationRequested)
                {
                    var message = await JarvisPipe.ReadAsync(server, cancellationToken);
                    if (message is null)
                        break;

                    await DispatchAsync(message);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (IOException)
            {
            }
            finally
            {
                CancelTurn();
                _connection = null;
            }
        }
    }

    private async Task DispatchAsync(WireMessage message)
    {
        switch (message.Type)
        {
            case WireMessageType.ListenStart:
                var generation = Interlocked.Increment(ref _generation);
                CancelTurn();
                _turn = new CancellationTokenSource();
                _capture = CancellationTokenSource.CreateLinkedTokenSource(_turn.Token);
                _ = RunTurnAsync(generation, _turn.Token, _capture.Token);
                break;

            case WireMessageType.ListenStop:
                _capture?.Cancel();
                break;

            case WireMessageType.Cancel:
                CancelTurn();
                await SendAsync(State(WireState.Idle));
                await SendAsync(new WireMessage { Type = WireMessageType.Done });
                break;
        }
    }

    private async Task RunTurnAsync(int generation, CancellationToken turnToken, CancellationToken captureToken)
    {
        try
        {
            if (!await EmitAsync(generation, State(WireState.Listening), turnToken))
                return;

            await using var audio = await _microphone.CaptureUntilReleaseAsync(captureToken, PublishLevel);
            if (turnToken.IsCancellationRequested || generation != Volatile.Read(ref _generation))
            {
                await EmitAsync(generation, State(WireState.Idle), CancellationToken.None);
                return;
            }

            if (audio.Length < 1000)
            {
                await FinishIdleAsync(generation);
                return;
            }

            if (!await EmitAsync(generation, State(WireState.Thinking), turnToken))
                return;

            var transcript = (await _speechToText.GetTextAsync(audio, cancellationToken: turnToken)).Text?.Trim();
            if (string.IsNullOrWhiteSpace(transcript))
            {
                await FinishIdleAsync(generation);
                return;
            }

            if (!await EmitAsync(generation, new WireMessage { Type = WireMessageType.Transcript, Text = transcript }, turnToken))
                return;

            var reply = new StringBuilder();
            await foreach (var chunk in _session.SendAsync(transcript, turnToken))
            {
                reply.Append(chunk);
                if (!await EmitAsync(generation, new WireMessage { Type = WireMessageType.TextDelta, Text = chunk }, turnToken))
                    return;
            }

            if (reply.Length == 0 || turnToken.IsCancellationRequested)
            {
                await FinishIdleAsync(generation);
                return;
            }

            if (!await EmitAsync(generation, State(WireState.Speaking), turnToken))
                return;

            var spoken = await _textToSpeech.GetAudioAsync(reply.ToString(), cancellationToken: turnToken);
            var content = spoken.Contents.OfType<DataContent>().FirstOrDefault();
            if (content?.Data is { Length: > 0 } data)
            {
                await using var playback = new MemoryStream(data.ToArray());
                await _speaker.PlayAsync(playback, turnToken, PublishLevel);
            }

            await FinishIdleAsync(generation);
        }
        catch (OperationCanceledException)
        {
            await EmitAsync(generation, State(WireState.Idle), CancellationToken.None);
        }
        catch (Exception exception)
        {
            if (generation != Volatile.Read(ref _generation))
                return;

            await SendAsync(new WireMessage { Type = WireMessageType.Error, Message = exception.Message });
            await FinishIdleAsync(generation);
        }
    }

    private async Task<bool> EmitAsync(int generation, WireMessage message, CancellationToken cancellationToken)
    {
        if (generation != Volatile.Read(ref _generation))
            return false;

        await SendAsync(message, cancellationToken);
        return true;
    }

    private async Task FinishIdleAsync(int generation)
    {
        if (!await EmitAsync(generation, State(WireState.Idle), CancellationToken.None))
            return;

        await EmitAsync(generation, new WireMessage { Type = WireMessageType.Done }, CancellationToken.None);
    }

    private void PublishLevel(float level)
    {
        var now = Environment.TickCount64;
        var previous = Interlocked.Read(ref _lastLevelAt);
        if (now - previous < 33)
            return;

        Interlocked.Exchange(ref _lastLevelAt, now);
        _ = SendAsync(new WireMessage
        {
            Type = WireMessageType.Level,
            Value = Math.Clamp(level, 0, 1)
        });
    }

    private void CancelTurn()
    {
        _capture?.Cancel();
        _turn?.Cancel();
        _capture = null;
        _turn = null;
    }

    private Task SendAsync(WireMessage message, CancellationToken cancellationToken = default)
    {
        var connection = _connection;
        if (connection is null)
            return Task.CompletedTask;

        return WriteAsync(connection, message, cancellationToken);
    }

    private async Task WriteAsync(Stream connection, WireMessage message, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            if (!connection.CanWrite)
                return;

            await JarvisPipe.WriteAsync(connection, message, cancellationToken);
        }
        catch (IOException)
        {
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static WireMessage State(string state) => new()
    {
        Type = WireMessageType.State,
        State = state
    };
}
