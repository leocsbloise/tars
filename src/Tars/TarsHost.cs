using System.Text;
using Tars.Protocol;
using Microsoft.Extensions.AI;

namespace Tars;

internal sealed class TarsHost
{
    private readonly TarsSession _session;
    private readonly IAudioCapture _microphone;
    private readonly ISpeechToTextClient _speechToText;
    private readonly ITextToSpeechClient _textToSpeech;
    private readonly IAudioPlayback _speaker;
    private readonly VoiceConversationLoop _conversation;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private Stream? _connection;
    private CancellationTokenSource? _sessionLifetime;
    private CancellationTokenSource? _turn;
    private CancellationTokenSource? _capture;
    private long _lastLevelAt;
    private int _generation;
    private int _manualTurn;
    private int _voicePaused;
    private string? _inputDeviceId;
    private string? _outputDeviceId;

    public TarsHost(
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
        _inputDeviceId = AudioDevices.DefaultCaptureId();
        _outputDeviceId = AudioDevices.DefaultRenderId();
        _microphone.SetDeviceId(_inputDeviceId);
        _speaker.SetDeviceId(_outputDeviceId);
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        Console.WriteLine($"Host ouvindo em \\\\.\\pipe\\{TarsPipe.Name}");
        Console.WriteLine("Always-on: diga \"Tars\" (Gemini STT). Follow-up armado apos cada resposta.");

        while (!cancellationToken.IsCancellationRequested)
        {
            await using var server = new System.IO.Pipes.NamedPipeServerStream(
                TarsPipe.Name,
                System.IO.Pipes.PipeDirection.InOut,
                1,
                System.IO.Pipes.PipeTransmissionMode.Byte,
                System.IO.Pipes.PipeOptions.Asynchronous);

            await server.WaitForConnectionAsync(cancellationToken);
            _connection = server;
            _sessionLifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var alwaysOn = Task.Run(() => RunAlwaysOnAsync(_sessionLifetime.Token), CancellationToken.None);

            try
            {
                await SendAsync(State(WireState.Idle), cancellationToken);
                await SendAsync(BuildDevicesMessage(), cancellationToken);

                while (server.IsConnected && !cancellationToken.IsCancellationRequested)
                {
                    var message = await TarsPipe.ReadAsync(server, cancellationToken);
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
                await _sessionLifetime.CancelAsync();
                CancelTurn();
                _conversation.Disarm();
                try
                {
                    await alwaysOn;
                }
                catch (OperationCanceledException)
                {
                }

                _sessionLifetime.Dispose();
                _sessionLifetime = null;
                _connection = null;
            }
        }
    }

    private async Task RunAlwaysOnAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (Volatile.Read(ref _manualTurn) != 0 || Volatile.Read(ref _voicePaused) != 0)
            {
                await Task.Delay(40, cancellationToken);
                continue;
            }

            var generation = Interlocked.Increment(ref _generation);
            _turn = new CancellationTokenSource();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _turn.Token);
            var turnToken = linked.Token;
            var requireWake = !_conversation.IsArmed;

            try
            {
                await EmitWatchingStateAsync(generation, turnToken);

                await using var audio = await _conversation.WaitForUtteranceAsync(turnToken, PublishLevel);
                if (turnToken.IsCancellationRequested || generation != Volatile.Read(ref _generation))
                    continue;

                if (audio is null || audio.Length < 1000)
                {
                    await FinishWatchingAsync(generation);
                    continue;
                }

                if (!await EmitAsync(generation, State(WireState.Listening), turnToken))
                    continue;

                var spoken = await ProcessUtteranceAsync(generation, audio, turnToken, requireWake, bypassWake: false);
                if (spoken && generation == Volatile.Read(ref _generation) && !turnToken.IsCancellationRequested)
                {
                    _conversation.Arm();
                    await EmitAsync(generation, State(WireState.Armed), CancellationToken.None);
                    await EmitAsync(generation, new WireMessage { Type = WireMessageType.Done }, CancellationToken.None);
                }
                else
                {
                    await FinishWatchingAsync(generation);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception exception)
            {
                if (generation != Volatile.Read(ref _generation))
                    continue;

                await SendAsync(new WireMessage { Type = WireMessageType.Error, Message = exception.Message });
                _conversation.Disarm();
                await FinishWatchingAsync(generation);
            }
        }
    }

    private async Task DispatchAsync(WireMessage message)
    {
        switch (message.Type)
        {
            case WireMessageType.ListenStart:
                Interlocked.Exchange(ref _manualTurn, 1);
                var generation = Interlocked.Increment(ref _generation);
                CancelTurn();
                _conversation.Disarm();
                _turn = new CancellationTokenSource();
                _capture = CancellationTokenSource.CreateLinkedTokenSource(_turn.Token);
                _ = RunManualTurnAsync(generation, _turn.Token, _capture.Token);
                break;

            case WireMessageType.ListenStop:
                _capture?.Cancel();
                break;

            case WireMessageType.Cancel:
                Interlocked.Exchange(ref _manualTurn, 0);
                CancelTurn();
                _conversation.Disarm();
                await SendAsync(State(WireState.Idle));
                await SendAsync(new WireMessage { Type = WireMessageType.Done });
                break;

            case WireMessageType.VoicePause:
                Interlocked.Exchange(ref _voicePaused, 1);
                Interlocked.Exchange(ref _manualTurn, 0);
                CancelTurn();
                _conversation.Disarm();
                await SendAsync(State(WireState.Idle));
                break;

            case WireMessageType.VoiceResume:
                Interlocked.Exchange(ref _voicePaused, 0);
                await SendAsync(State(WireState.Idle));
                break;

            case WireMessageType.SetInputDevice:
                _inputDeviceId = string.IsNullOrWhiteSpace(message.DeviceId) ? AudioDevices.DefaultCaptureId() : message.DeviceId;
                _microphone.SetDeviceId(_inputDeviceId);
                await SendAsync(BuildDevicesMessage());
                break;

            case WireMessageType.SetOutputDevice:
                _outputDeviceId = string.IsNullOrWhiteSpace(message.DeviceId) ? AudioDevices.DefaultRenderId() : message.DeviceId;
                _speaker.SetDeviceId(_outputDeviceId);
                await SendAsync(BuildDevicesMessage());
                break;
        }
    }

    private WireMessage BuildDevicesMessage() => new()
    {
        Type = WireMessageType.Devices,
        InputDevices = AudioDevices.ListCapture(),
        OutputDevices = AudioDevices.ListRender(),
        SelectedInputId = _inputDeviceId,
        SelectedOutputId = _outputDeviceId
    };

    private async Task RunManualTurnAsync(int generation, CancellationToken turnToken, CancellationToken captureToken)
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
                await FinishWatchingAsync(generation);
                return;
            }

            var spoken = await ProcessUtteranceAsync(generation, audio, turnToken, requireWake: false, bypassWake: true);
            if (spoken && generation == Volatile.Read(ref _generation) && !turnToken.IsCancellationRequested)
            {
                _conversation.Arm();
                await EmitAsync(generation, State(WireState.Armed), CancellationToken.None);
                await EmitAsync(generation, new WireMessage { Type = WireMessageType.Done }, CancellationToken.None);
            }
            else
            {
                await FinishWatchingAsync(generation);
            }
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
            await FinishWatchingAsync(generation);
        }
        finally
        {
            Interlocked.Exchange(ref _manualTurn, 0);
        }
    }

    private async Task<bool> ProcessUtteranceAsync(
        int generation,
        Stream audio,
        CancellationToken turnToken,
        bool requireWake,
        bool bypassWake)
    {
        var transcript = (await _speechToText.GetTextAsync(audio, cancellationToken: turnToken)).Text?.Trim();
        if (string.IsNullOrWhiteSpace(transcript))
            return false;

        if (!bypassWake && requireWake && !WakeGate.IsAddressedToTars(transcript))
            return false;

        if (!bypassWake)
            transcript = WakeGate.StripWakePhrase(transcript);

        if (string.IsNullOrWhiteSpace(transcript))
            return false;

        if (!await EmitAsync(generation, State(WireState.Thinking), turnToken))
            return false;

        if (!await EmitAsync(generation, new WireMessage { Type = WireMessageType.Transcript, Text = transcript }, turnToken))
            return false;

        var reply = new StringBuilder();
        await foreach (var chunk in _session.SendAsync(transcript, turnToken))
        {
            reply.Append(chunk);
            if (!await EmitAsync(generation, new WireMessage { Type = WireMessageType.TextDelta, Text = chunk }, turnToken))
                return false;
        }

        if (reply.Length == 0 || turnToken.IsCancellationRequested)
            return false;

        if (!await EmitAsync(generation, State(WireState.Speaking), turnToken))
            return false;

        var spoken = await _textToSpeech.GetAudioAsync(reply.ToString(), cancellationToken: turnToken);
        var content = spoken.Contents.OfType<DataContent>().FirstOrDefault();
        if (content?.Data is { Length: > 0 } data)
        {
            await using var playback = new MemoryStream(data.ToArray());
            await _speaker.PlayAsync(playback, turnToken, PublishLevel);
        }

        return !turnToken.IsCancellationRequested;
    }

    private async Task EmitWatchingStateAsync(int generation, CancellationToken cancellationToken)
    {
        var state = _conversation.IsArmed ? WireState.Armed : WireState.Idle;
        await EmitAsync(generation, State(state), cancellationToken);
    }

    private async Task<bool> EmitAsync(int generation, WireMessage message, CancellationToken cancellationToken)
    {
        if (generation != Volatile.Read(ref _generation))
            return false;

        await SendAsync(message, cancellationToken);
        return true;
    }

    private async Task FinishWatchingAsync(int generation)
    {
        _conversation.Disarm();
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

            await TarsPipe.WriteAsync(connection, message, cancellationToken);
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
