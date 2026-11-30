using System.Text;
using Tars.Browser;
using Tars.Mesh;
using Tars.Protocol;
using Tars.Voice.Dsp;
using Tars.Voice.Wake;
using Microsoft.Extensions.AI;

namespace Tars;

internal sealed class TarsHost
{
    private static readonly string[] WakeEngines = ["enrolled", "onnx", "whisper"];

    private readonly TarsSession _session;
    private readonly IAudioCapture _microphone;
    private readonly ISpeechToTextClient _speechToText;
    private readonly ITextToSpeechClient _textToSpeech;
    private readonly IAudioPlayback _speaker;
    private readonly VoiceConversationLoop _conversation;
    private readonly WakeSession _wake;
    private readonly WakeEnrollmentService _enrollment;
    private readonly WakeTemplateStore _templates;
    private readonly UserProfileStore _profiles;
    private readonly OnboardingController _onboarding;
    private readonly BrowserPipeBridge _browser;
    private readonly MeshPipeBridge _mesh;
    private readonly IAudioPreprocessor _preprocessor;
    private readonly BargeInMonitor _bargeIn;
    private readonly BargeInOptions _bargeOptions;
    private readonly string _configPath;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private Stream? _connection;
    private CancellationTokenSource? _sessionLifetime;
    private CancellationTokenSource? _turn;
    private CancellationTokenSource? _capture;
    private CancellationTokenSource? _enrollmentCts;
    private CancellationTokenSource? _micCalibrateCts;
    private TaskCompletionSource? _enrollmentDone;
    private long _lastLevelAt;
    private int _generation;
    private int _manualTurn;
    private int _voicePaused;
    private int _enrolling;
    private int _micCalibrating;
    private int _onboardingActive;
    private int _forceFollowUp;
    private string? _inputDeviceId;
    private string? _outputDeviceId;

    public TarsHost(
        TarsSession session,
        IAudioCapture microphone,
        ISpeechToTextClient speechToText,
        ITextToSpeechClient textToSpeech,
        IAudioPlayback speaker,
        IWakeWordDetectorFactory wakeFactory,
        WakeEnrollmentService enrollment,
        WakeTemplateStore templates,
        UserProfileStore profiles,
        BrowserPipeBridge browser,
        MeshPipeBridge mesh,
        IAudioPreprocessor preprocessor,
        BargeInOptions bargeOptions,
        WakeEngineKind initialWakeEngine,
        string configPath)
    {
        _session = session;
        _microphone = microphone;
        _speechToText = speechToText;
        _textToSpeech = textToSpeech;
        _speaker = speaker;
        _conversation = new VoiceConversationLoop(microphone);
        _wake = new WakeSession(wakeFactory, initialWakeEngine);
        _enrollment = enrollment;
        _templates = templates;
        _profiles = profiles;
        _browser = browser;
        _mesh = mesh;
        _preprocessor = preprocessor;
        _bargeOptions = bargeOptions;
        _bargeIn = new BargeInMonitor(preprocessor, bargeOptions);
        _configPath = configPath;
        Console.WriteLine(_bargeOptions.Enabled
            ? $"Barge-in: ligado (grace={_bargeOptions.GraceMs}ms, minSpeech={_bargeOptions.MinSpeechMs}ms)."
            : "Barge-in: desligado.");
        _inputDeviceId = AudioDevices.DefaultCaptureId();
        _outputDeviceId = AudioDevices.DefaultRenderId();
        _microphone.SetDeviceId(_inputDeviceId);
        _speaker.SetDeviceId(_outputDeviceId);
        _session.UpsertProfileBlock(_profiles.RenderSystemBlock());
        var voiceId = textToSpeech is ElevenSpeechSynthesizer eleven
            ? eleven.VoiceId
            : "default";
        var speechBank = new OnboardingSpeechBank(voiceId);
        _onboarding = new OnboardingController(
            session,
            microphone,
            speechToText,
            textToSpeech,
            speaker,
            speechBank,
            profiles,
            SendAsync,
            RunOnboardingEnrollmentAsync,
            PublishLevel);
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        Console.WriteLine($"Host ouvindo em \\\\.\\pipe\\{TarsPipe.Name}");
        Console.WriteLine(
            $"Always-on: diga \"{WakeEnrollmentService.Phrase}\" ({WakeEngineKindParser.DisplayName(_wake.Kind)}). " +
            "STT ativo: ElevenLabs. Follow-up armado apos cada resposta.");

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
            _browser.Bind(SendAsync);
            _mesh.Bind(SendAsync);
            _sessionLifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var alwaysOn = Task.Run(() => RunAlwaysOnAsync(_sessionLifetime.Token), CancellationToken.None);

            try
            {
                // Trava always-on antes do gate; o onboarding libera ao terminar.
                Interlocked.Exchange(ref _onboardingActive, 1);
                await SendAsync(State(WireState.Idle), cancellationToken);
                await SendAsync(BuildDevicesMessage(), cancellationToken);
                _ = Task.Run(() => RunOnboardingGateAsync(_sessionLifetime.Token), CancellationToken.None);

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
                _browser.Unbind();
                _mesh.Unbind();
                _connection = null;
            }
        }

        await _wake.DisposeAsync();
    }

    private async Task RunAlwaysOnAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (Volatile.Read(ref _manualTurn) != 0
                || Volatile.Read(ref _voicePaused) != 0
                || Volatile.Read(ref _enrolling) != 0
                || Volatile.Read(ref _micCalibrating) != 0
                || Volatile.Read(ref _onboardingActive) != 0)
            {
                await Task.Delay(40, cancellationToken);
                continue;
            }

            var generation = Interlocked.Increment(ref _generation);
            _turn = new CancellationTokenSource();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _turn.Token);
            var turnToken = linked.Token;

            try
            {
                await EmitWatchingStateAsync(generation, turnToken);

                if (!_conversation.IsArmed)
                {
                    await using var frames = new MicFrameSource(_inputDeviceId, _preprocessor) { OnLevel = PublishLevel };
                    await _wake.WaitForWakeAsync(frames, turnToken);
                    if (turnToken.IsCancellationRequested || generation != Volatile.Read(ref _generation))
                        continue;
                }

                if (!await EmitAsync(generation, State(WireState.Listening), turnToken))
                    continue;

                // Após wake (ou follow-up armado): captura o comando até silêncio.
                await using var audio = await CaptureCommandAsync(turnToken);

                if (turnToken.IsCancellationRequested || generation != Volatile.Read(ref _generation))
                    continue;

                if (audio is null || audio.Length < 1000)
                {
                    await FinishWatchingAsync(generation);
                    continue;
                }

                // Wake acústico já autorizou; strip só remove "Tars" do texto.
                var spoken = await ProcessUtteranceAsync(
                    generation,
                    audio,
                    turnToken,
                    requireWake: false,
                    bypassWake: false);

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
                if (Interlocked.Exchange(ref _forceFollowUp, 0) == 1)
                    _conversation.Arm();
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
                // Space / cancel durante fala: após parar, always-on entra em follow-up sem wake.
                Interlocked.Exchange(ref _forceFollowUp, 1);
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

            case WireMessageType.SetWakeEngine:
                var kind = WakeEngineKindParser.Parse(message.WakeEngine);
                CancelTurn();
                await _wake.SwitchEngineAsync(kind);
                WakeSettingsStore.Save(_configPath, kind);
                await SendAsync(BuildDevicesMessage());
                break;

            case WireMessageType.EnrollmentStart:
                await StartEnrollmentAsync();
                break;

            case WireMessageType.EnrollmentCancel:
                await CancelEnrollmentAsync();
                break;

            case WireMessageType.EnrollmentCommit:
                await CommitEnrollmentAsync();
                break;

            case WireMessageType.EnrollmentClear:
                await ClearEnrollmentAsync();
                break;

            case WireMessageType.MicCalibrateStart:
                await StartMicCalibrationAsync();
                break;

            case WireMessageType.MicCalibrateCancel:
                await CancelMicCalibrationAsync();
                break;

            case WireMessageType.OnboardingVisualDone:
                _onboarding.SignalVisualDone();
                break;

            case WireMessageType.BrowserResult:
                _browser.HandleResult(message);
                break;

            case WireMessageType.MeshResult:
                _mesh.HandleResult(message);
                break;

            case WireMessageType.SetBrowserEnabled:
                BrowserSettingsStore.Save(new BrowserSettings { Enabled = message.Enabled == true });
                break;
        }
    }

    private async Task RunOnboardingGateAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _onboarding.RunAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Onboarding: erro — {ex.Message}");
            await SendAsync(new WireMessage { Type = WireMessageType.Error, Message = ex.Message }, CancellationToken.None);
            await SendAsync(new WireMessage
            {
                Type = WireMessageType.OnboardingPhase,
                State = WireOnboardingPhase.Ready,
                Text = "Pronto"
            }, CancellationToken.None);
        }
        finally
        {
            Interlocked.Exchange(ref _onboardingActive, 0);
        }
    }

    private async Task RunOnboardingEnrollmentAsync(CancellationToken cancellationToken)
    {
        _enrollmentDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (cancellationToken.Register(() => _enrollmentDone.TrySetCanceled(cancellationToken)))
        {
            await StartEnrollmentAsync();
            await _enrollmentDone.Task;
        }
    }

    private WireMessage BuildDevicesMessage() => new()
    {
        Type = WireMessageType.Devices,
        InputDevices = AudioDevices.ListCapture(),
        OutputDevices = AudioDevices.ListRender(),
        SelectedInputId = _inputDeviceId,
        SelectedOutputId = _outputDeviceId,
        WakeEngine = WakeEngineKindParser.ToWire(_wake.Kind),
        AvailableWakeEngines = WakeEngines,
        WakeEnrolled = _templates.HasEnrollment
    };

    private async Task StartEnrollmentAsync()
    {
        Console.WriteLine($"Enrollment: iniciando frase \"{WakeEnrollmentService.Phrase}\"");
        StopEnrollmentInternal();
        CancelTurn();
        _conversation.Disarm();
        Interlocked.Exchange(ref _enrolling, 1);
        _enrollment.Begin();
        _enrollmentCts = new CancellationTokenSource();
        await SendAsync(new WireMessage
        {
            Type = WireMessageType.EnrollmentProgress,
            Value = 0,
            Text = $"Ouvindo… diga {WakeEnrollmentService.Phrase} (0/{WakeEnrollmentService.TargetSamples})",
            Message = null
        });
        _ = RunEnrollmentAsync(_enrollmentCts.Token);
    }

    private async Task CancelEnrollmentAsync()
    {
        var wasActive = Volatile.Read(ref _enrolling) != 0 || _enrollment.IsActive;
        StopEnrollmentInternal();
        if (wasActive)
        {
            await SendAsync(new WireMessage
            {
                Type = WireMessageType.EnrollmentProgress,
                Value = -1,
                Text = "Matricula cancelada"
            });
        }

        _enrollmentDone?.TrySetCanceled();
    }

    private void StopEnrollmentInternal()
    {
        _enrollmentCts?.Cancel();
        _enrollmentCts = null;
        _enrollment.Cancel();
        Interlocked.Exchange(ref _enrolling, 0);
    }

    private async Task CommitEnrollmentAsync()
    {
        var accepted = _enrollment.AcceptedCount;
        var profile = _enrollment.Commit();
        _enrollmentCts?.Cancel();
        _enrollmentCts = null;
        Interlocked.Exchange(ref _enrolling, 0);

        if (profile is null)
        {
            await SendAsync(new WireMessage
            {
                Type = WireMessageType.EnrollmentProgress,
                Value = accepted,
                Text = $"Diga {WakeEnrollmentService.Phrase}",
                Message = $"Precisa de pelo menos {WakeEnrollmentService.MinimumSamples} amostras."
            });
            return;
        }

        Console.WriteLine($"Enrollment: commit com {profile.Templates.Count} templates (limiar {profile.Threshold:F2}).");
        _templates.InvalidateCache();
        CancelTurn();
        await _wake.SwitchEngineAsync(WakeEngineKind.Enrolled);
        WakeSettingsStore.Save(_configPath, WakeEngineKind.Enrolled);
        await SendAsync(new WireMessage
        {
            Type = WireMessageType.EnrollmentProgress,
            Value = profile.Templates.Count,
            Text = "Matricula concluida"
        });
        await SendAsync(BuildDevicesMessage());
        _enrollmentDone?.TrySetResult();
    }

    private async Task ClearEnrollmentAsync()
    {
        StopEnrollmentInternal();
        _templates.Clear();
        if (_wake.Kind == WakeEngineKind.Enrolled)
        {
            CancelTurn();
            await _wake.SwitchEngineAsync(WakeEngineKind.Onnx);
            WakeSettingsStore.Save(_configPath, WakeEngineKind.Onnx);
        }

        await SendAsync(BuildDevicesMessage());
        await SendAsync(new WireMessage
        {
            Type = WireMessageType.EnrollmentProgress,
            Value = -1,
            Text = "Matricula apagada"
        });
    }

    private async Task StartMicCalibrationAsync()
    {
        if (Volatile.Read(ref _enrolling) != 0 || Volatile.Read(ref _onboardingActive) != 0)
        {
            await SendAsync(new WireMessage
            {
                Type = WireMessageType.MicCalibrateProgress,
                State = WireMicCalibrateStep.Failed,
                Value = 1,
                Text = "Calibração indisponível",
                Message = "Termine a matrícula ou o onboarding antes de calibrar o microfone."
            });
            return;
        }

        await CancelMicCalibrationAsync();
        CancelTurn();
        _conversation.Disarm();
        Interlocked.Exchange(ref _micCalibrating, 1);
        _micCalibrateCts = new CancellationTokenSource();
        var token = _micCalibrateCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var runner = new MicGateCalibrationRunner(
                    _preprocessor,
                    SendAsync,
                    PublishLevel,
                    _inputDeviceId);
                await runner.RunAsync(token);
            }
            catch (OperationCanceledException)
            {
                await SendAsync(new WireMessage
                {
                    Type = WireMessageType.MicCalibrateProgress,
                    State = WireMicCalibrateStep.Failed,
                    Value = 1,
                    Text = "Calibração cancelada",
                    Message = "Calibração cancelada."
                });
            }
            catch (Exception ex)
            {
                await SendAsync(new WireMessage
                {
                    Type = WireMessageType.MicCalibrateProgress,
                    State = WireMicCalibrateStep.Failed,
                    Value = 1,
                    Text = "Calibração falhou",
                    Message = ex.Message
                });
            }
            finally
            {
                Interlocked.Exchange(ref _micCalibrating, 0);
            }
        }, CancellationToken.None);
    }

    private Task CancelMicCalibrationAsync()
    {
        _micCalibrateCts?.Cancel();
        _micCalibrateCts?.Dispose();
        _micCalibrateCts = null;
        Interlocked.Exchange(ref _micCalibrating, 0);
        return Task.CompletedTask;
    }

    private async Task RunEnrollmentAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && _enrollment.IsActive)
            {
                if (_enrollment.AcceptedCount >= WakeEnrollmentService.TargetSamples)
                {
                    Console.WriteLine("Enrollment: meta de amostras atingida — commit automatico.");
                    await CommitEnrollmentAsync();
                    return;
                }

                var index = _enrollment.AcceptedCount;
                Console.WriteLine($"Enrollment: aguardando amostra {index + 1}/{WakeEnrollmentService.TargetSamples}");
                await SendAsync(new WireMessage
                {
                    Type = WireMessageType.EnrollmentProgress,
                    Value = index,
                    Text = $"Ouvindo… diga {WakeEnrollmentService.Phrase} ({index}/{WakeEnrollmentService.TargetSamples})"
                });

                await using var audio = await _microphone.CaptureUtteranceAsync(
                    cancellationToken,
                    PublishLevel,
                    waitForSpeech: true,
                    endSilence: TimeSpan.FromMilliseconds(400));

                if (cancellationToken.IsCancellationRequested)
                    break;

                using var memory = new MemoryStream();
                await audio.CopyToAsync(memory, cancellationToken);
                var wav = memory.ToArray();
                var pcm = ExtractPcm16FromWav(wav);
                var trimmed = WakeAudio.TrimSilence(pcm);
                Console.WriteLine(
                    $"Enrollment: capturado {pcm.Length} bytes PCM " +
                    $"({pcm.Length / (float)(WakeAudio.SampleRate * 2):F2}s bruto, " +
                    $"{trimmed.Length / (float)(WakeAudio.SampleRate * 2):F2}s aparado)");

                var result = _enrollment.TryAddSample(pcm);
                if (result.Accepted)
                    Console.WriteLine($"Enrollment: amostra ACEITA ({result.AcceptedCount}/{result.TargetCount})");
                else
                    Console.WriteLine($"Enrollment: amostra REJEITADA — {result.Error}");

                await SendAsync(new WireMessage
                {
                    Type = WireMessageType.EnrollmentProgress,
                    Value = result.AcceptedCount,
                    Text = result.Accepted
                        ? $"Amostra {result.AcceptedCount}/{result.TargetCount} ok — diga de novo"
                        : $"Ouvindo… diga {WakeEnrollmentService.Phrase} ({result.AcceptedCount}/{result.TargetCount})",
                    Message = result.Accepted ? null : result.Error
                });
            }
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("Enrollment: cancelado.");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Enrollment: erro — {ex.Message}");
            await SendAsync(new WireMessage
            {
                Type = WireMessageType.EnrollmentProgress,
                Value = _enrollment.AcceptedCount,
                Text = $"Erro na matricula",
                Message = ex.Message
            });
            Interlocked.Exchange(ref _enrolling, 0);
            _enrollment.Cancel();
        }
    }

    private static byte[] ExtractPcm16FromWav(byte[] wav)
    {
        // WAV mínimo: 44-byte header RIFF. Se não for WAV, assume PCM cru.
        if (wav.Length > 44
            && wav[0] == (byte)'R'
            && wav[1] == (byte)'I'
            && wav[2] == (byte)'F'
            && wav[3] == (byte)'F')
        {
            // Procura chunk "data".
            for (var i = 12; i + 8 < wav.Length; i++)
            {
                if (wav[i] == (byte)'d' && wav[i + 1] == (byte)'a' && wav[i + 2] == (byte)'t' && wav[i + 3] == (byte)'a')
                {
                    var size = BitConverter.ToInt32(wav, i + 4);
                    var start = i + 8;
                    size = Math.Clamp(size, 0, wav.Length - start);
                    var pcm = new byte[size];
                    Buffer.BlockCopy(wav, start, pcm, 0, size);
                    return pcm;
                }
            }

            return wav.AsSpan(44).ToArray();
        }

        return wav;
    }

    private async Task<Stream?> CaptureCommandAsync(CancellationToken turnToken)
    {
        if (_conversation.IsArmed)
        {
            var remaining = _conversation.RemainingArmed;
            if (remaining <= TimeSpan.Zero)
            {
                _conversation.Disarm();
                return null;
            }

            using var armed = CancellationTokenSource.CreateLinkedTokenSource(turnToken);
            armed.CancelAfter(remaining);
            try
            {
                var followUp = await _microphone.CaptureUtteranceAsync(
                    armed.Token,
                    PublishLevel,
                    waitForSpeech: true);
                if (followUp.Length >= 1000)
                {
                    _conversation.Disarm();
                    return followUp;
                }

                await followUp.DisposeAsync();
            }
            catch (OperationCanceledException) when (!turnToken.IsCancellationRequested)
            {
            }

            _conversation.Disarm();
            return null;
        }

        // Após wake: janela curta para o comando (senão volta a escutar "Tars").
        using var commandWindow = CancellationTokenSource.CreateLinkedTokenSource(turnToken);
        commandWindow.CancelAfter(VoiceConversationLoop.FollowUpWindow);
        try
        {
            return await _microphone.CaptureUtteranceAsync(
                commandWindow.Token,
                PublishLevel,
                waitForSpeech: true);
        }
        catch (OperationCanceledException) when (!turnToken.IsCancellationRequested)
        {
            return null;
        }
    }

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

        var replyText = reply.ToString();
        Console.WriteLine($"TTS << {replyText}");
        var speak = await SpeakReplyAsync(replyText, generation, turnToken);
        if (speak == SpeakOutcome.Barged)
        {
            if (!await EmitAsync(generation, State(WireState.Listening), turnToken))
                return false;

            try
            {
                await using var bargeAudio = await _microphone.CaptureUtteranceAsync(
                    turnToken,
                    PublishLevel,
                    waitForSpeech: true,
                    endSilence: TimeSpan.FromMilliseconds(800));
                if (bargeAudio.Length < 1000 || turnToken.IsCancellationRequested)
                    return false;

                // Já estávamos em conversa — não exige wake de novo.
                return await ProcessUtteranceAsync(
                    generation,
                    bargeAudio,
                    turnToken,
                    requireWake: false,
                    bypassWake: true);
            }
            catch (OperationCanceledException) when (!turnToken.IsCancellationRequested)
            {
                return false;
            }
        }

        return speak == SpeakOutcome.Completed;
    }

    private async Task<SpeakOutcome> SpeakReplyAsync(
        string replyText,
        int generation,
        CancellationToken turnToken)
    {
        if (!await EmitAsync(generation, State(WireState.Speaking), turnToken))
            return SpeakOutcome.Cancelled;

        var spoken = await _textToSpeech.GetAudioAsync(replyText, cancellationToken: turnToken);
        if (turnToken.IsCancellationRequested)
            return SpeakOutcome.Cancelled;

        var content = spoken.Contents.OfType<DataContent>().FirstOrDefault();
        if (content?.Data is not { Length: > 0 } data)
            return SpeakOutcome.Failed;

        await using var playback = new MemoryStream(data.ToArray());
        if (!_bargeOptions.Enabled)
        {
            await _speaker.PlayAsync(playback, turnToken, PublishLevel);
            return turnToken.IsCancellationRequested ? SpeakOutcome.Cancelled : SpeakOutcome.Completed;
        }

        using var playCts = CancellationTokenSource.CreateLinkedTokenSource(turnToken);
        var playTask = _speaker.PlayAsync(playback, playCts.Token, PublishLevel);
        var bargeTask = _bargeIn.WaitForBargeAsync(_inputDeviceId, PublishLevel, playCts.Token);

        var done = await Task.WhenAny(playTask, bargeTask);
        if (done == bargeTask)
        {
            var hit = false;
            try
            {
                hit = await bargeTask;
            }
            catch (OperationCanceledException)
            {
            }

            if (hit)
            {
                Console.WriteLine("Barge-in: voz detectada — interrompendo TTS.");
                playCts.Cancel();
                try
                {
                    await playTask;
                }
                catch (OperationCanceledException)
                {
                }

                return SpeakOutcome.Barged;
            }
        }

        try
        {
            await playTask;
        }
        catch (OperationCanceledException) when (turnToken.IsCancellationRequested)
        {
            return SpeakOutcome.Cancelled;
        }
        catch (OperationCanceledException)
        {
            return SpeakOutcome.Cancelled;
        }

        // Cancela o monitor se o play terminou primeiro.
        playCts.Cancel();
        try
        {
            await bargeTask;
        }
        catch (OperationCanceledException)
        {
        }

        return turnToken.IsCancellationRequested ? SpeakOutcome.Cancelled : SpeakOutcome.Completed;
    }

    private enum SpeakOutcome
    {
        Completed,
        Barged,
        Cancelled,
        Failed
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
