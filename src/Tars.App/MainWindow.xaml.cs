using Tars.App.Vision;
using Tars.Protocol;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using Windows.UI;

namespace Tars.App;

public sealed partial class MainWindow : Window
{
    private readonly SpacetimeMesh _mesh = new();
    private readonly TarsPipeClient _client = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _errorTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _visionTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly CameraSession _camera = new();
    private readonly HandOverlayVisual _normalHand = new();
    private readonly HandFeatureSmoother _handSmoother = new();
    private readonly AtmospherePlayer _atmosphere = new();
    private AtmosphereSettings _atmosphereSettings = AtmosphereSettingsStore.Load();
    private bool _suppressAtmosphereToggle;
    private BrowserPanelController? _browser;
    private BrowserSettings _browserSettings = BrowserSettingsStore.Load();
    private bool _suppressBrowserToggle;
    private HandLandmarker? _landmarker;

    private int _mode;
    private int _targetAudioBits;
    private int _handPresenceBits;
    private int _handNormXBits = BitConverter.SingleToInt32Bits(0.5f);
    private int _handNormYBits = BitConverter.SingleToInt32Bits(0.5f);
    private float _meshPanX;
    private float _meshPanY;
    private float _pinchAnchorX;
    private float _pinchAnchorY;
    private float _pinchPanBaseX;
    private float _pinchPanBaseY;
    private bool _pinching;
    private bool _suppressDeviceEvents;
    private bool _suppressCameraEvents;
    private bool _previewVisible;
    private bool _settingsOpen;
    private bool _mirrorPreview = true;
    private bool _exitConfirmOpen;
    private bool _micCalibrating;
    private int _visionBusy;
    private bool _enrolling;
    private bool _wakeEnrolled;
    private bool _shellReady;
    private bool _welcomeStarted;
    private string? _captionOverride;
    private string? _onboardingCaption;

    public MainWindow()
    {
        InitializeComponent();

        SystemBackdrop = null;
        TrySetWindowIcon();
        RegisterGlobalAccelerators();
        EnterFullScreen();
        SyncFullScreenButton();

        _normalHand.Attach(HandOverlay);
        ApplyShellLock(ready: false);
        ApplyAtmosphereSettingsToUi();
        _atmosphere.ApplySettings(_atmosphereSettings);

        _browser = new BrowserPanelController(
            BrowserViewHost,
            BrowserLayer,
            BrowserPortal,
            BrowserCloseButton,
            SyncBrowserPortalToMesh,
            (w, h) => _mesh.SetBrowserSize(w, h));
        ApplyBrowserSettingsToUi();

        if (Content is FrameworkElement root)
            root.SizeChanged += (_, _) =>
            {
                if (_browser?.IsVisible == true)
                    SyncBrowserPortalToMesh();
            };

        _mesh.WelcomeIntroCompleted += OnWelcomeIntroCompleted;
        _client.MessageReceived += OnPipeMessage;
        _errorTimer.Tick += (_, _) =>
        {
            _errorTimer.Stop();
            _captionOverride = null;
            ApplyCaption();
        };
        _visionTimer.Tick += OnVisionTick;

        Closed += OnClosed;
        _ = _client.RunAsync(_lifetime.Token);
    }

    private void ApplyShellLock(bool ready)
    {
        _shellReady = ready;
        SettingsButton.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        _atmosphere.SetShellReady(ready);
        if (!ready)
        {
            _visionTimer.Stop();
            _normalHand.Hide();
            CameraPanel.Visibility = Visibility.Collapsed;
            _browser?.SetVisible(false);
            ClearHandHover();
        }
        else
        {
            _atmosphere.NotifyShellMode((ShellMode)Volatile.Read(ref _mode));
            // Browser não abre sozinho no ready — evita init WebView2 no startup.
        }
    }

    private void ApplyAtmosphereSettingsToUi()
    {
        _suppressAtmosphereToggle = true;
        try
        {
            AtmosphereToggle.IsOn = _atmosphereSettings.Enabled;
        }
        finally
        {
            _suppressAtmosphereToggle = false;
        }
    }

    private void OnAtmosphereToggled(object sender, RoutedEventArgs args)
    {
        if (_suppressAtmosphereToggle)
            return;

        _atmosphereSettings.Enabled = AtmosphereToggle.IsOn;
        if (string.IsNullOrWhiteSpace(_atmosphereSettings.TrackPath))
            _atmosphereSettings.TrackPath = AtmosphereSettingsStore.ResolveDefaultTrackPath() ?? "";

        AtmosphereSettingsStore.Save(_atmosphereSettings);
        _atmosphere.ApplySettings(_atmosphereSettings);
        _atmosphere.SetShellReady(_shellReady);
        _atmosphere.NotifyShellMode((ShellMode)Volatile.Read(ref _mode));
    }

    private void ApplyBrowserSettingsToUi()
    {
        _suppressBrowserToggle = true;
        try
        {
            BrowserToggle.IsOn = _browserSettings.Enabled;
        }
        finally
        {
            _suppressBrowserToggle = false;
        }

        // Enabled só libera tools; o painel abre via show/goto (ou toggle ON).
        if (!_browserSettings.Enabled)
        {
            _browser?.SetVisible(false);
            _mesh.HideBrowserEntity();
        }
    }

    private void OnBrowserToggled(object sender, RoutedEventArgs args)
    {
        if (_suppressBrowserToggle)
            return;

        _browserSettings.Enabled = BrowserToggle.IsOn;
        BrowserSettingsStore.Save(_browserSettings);

        if (_browserSettings.Enabled)
        {
            _browser?.SetVisible(true);
            SyncBrowserPortalToMesh();
        }
        else
        {
            _browser?.SetVisible(false);
            _mesh.HideBrowserEntity();
        }

        _ = _client.SendAsync(new WireMessage
        {
            Type = WireMessageType.SetBrowserEnabled,
            Enabled = _browserSettings.Enabled
        });
    }

    private int _portalSyncQueued;
    private float _lastPortalLeft = float.NaN;
    private float _lastPortalTop = float.NaN;

    private void SyncBrowserPortalToMesh()
    {
        if (_browser is null || !_browser.IsVisible)
        {
            _mesh.HideBrowserEntity();
            _lastPortalLeft = float.NaN;
            return;
        }

        _mesh.ShowBrowserEntity();
        if (!_mesh.TryGetBrowserScreen(out var left, out var top, out var width, out var height))
            return;

        _browser.PlaceAtScreen(left, top, width, height);
        _lastPortalLeft = left;
        _lastPortalTop = top;
    }

    /// <summary>Atualiza posição do portal com o pan — throttled, sem reflow por frame.</summary>
    private void QueueBrowserPortalSync()
    {
        if (_browser is null || !_browser.IsVisible)
            return;

        if (!_mesh.TryGetBrowserScreen(out var left, out var top, out _, out _))
            return;

        if (!float.IsNaN(_lastPortalLeft)
            && Math.Abs(_lastPortalLeft - left) < 0.5f
            && Math.Abs(_lastPortalTop - top) < 0.5f)
            return;

        if (Interlocked.Exchange(ref _portalSyncQueued, 1) != 0)
            return;

        DispatcherQueue.TryEnqueue(() =>
        {
            Interlocked.Exchange(ref _portalSyncQueued, 0);
            SyncBrowserPortalToMesh();
        });
    }

    private void OnWelcomeIntroCompleted()
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            await _client.SendAsync(new WireMessage { Type = WireMessageType.OnboardingVisualDone });
        });
    }

    private void TrySetWindowIcon()
    {
        try
        {
            var ico = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Icons", "tars.ico");
            if (System.IO.File.Exists(ico))
                AppWindow.SetIcon(ico);
        }
        catch
        {
            // ícone opcional
        }
    }

    private void RegisterGlobalAccelerators()
    {
        // Reforça F11/Esc no root (além do XAML) para funcionar com foco na malha.
        if (Content is not UIElement root)
            return;

        var f11 = new KeyboardAccelerator { Key = VirtualKey.F11 };
        f11.Invoked += OnF11Accelerator;
        root.KeyboardAccelerators.Add(f11);

        var esc = new KeyboardAccelerator { Key = VirtualKey.Escape };
        esc.Invoked += OnEscapeAccelerator;
        root.KeyboardAccelerators.Add(esc);

        var space = new KeyboardAccelerator { Key = VirtualKey.Space };
        space.Invoked += OnSpaceInterruptAccelerator;
        root.KeyboardAccelerators.Add(space);
    }

    private void EnterFullScreen()
    {
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
    }

    private void ExitFullScreen()
    {
        AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.Maximize();
    }

    private void ToggleFullScreen()
    {
        if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
            ExitFullScreen();
        else
            EnterFullScreen();
        SyncFullScreenButton();
    }

    private void SyncFullScreenButton()
    {
        FullScreenToggleButton.Content =
            AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen
                ? "JANELA"
                : "TELA CHEIA";
    }

    private void OnF11Accelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        ToggleFullScreen();
        args.Handled = true;
    }

    private void OnEscapeAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        _ = ConfirmAndExitAsync();
    }

    private void OnSpaceInterruptAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        var mode = (ShellMode)Volatile.Read(ref _mode);
        if (mode is not (ShellMode.Speaking or ShellMode.Thinking) || _settingsOpen || _exitConfirmOpen)
            return;

        args.Handled = true;
        ShowNotice("INTERROMPIDO");
        _ = _client.SendAsync(new WireMessage { Type = WireMessageType.Cancel });
    }

    private void OnExitApp(object sender, RoutedEventArgs args) =>
        _ = ConfirmAndExitAsync();

    private async Task ConfirmAndExitAsync()
    {
        if (_exitConfirmOpen)
            return;

        if (Content is not UIElement root || root.XamlRoot is null)
        {
            Close();
            return;
        }

        _exitConfirmOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = root.XamlRoot,
                Title = "Encerrar o Tars?",
                Content = "Tem certeza de que deseja fechar o aplicativo?",
                PrimaryButtonText = "Sim",
                CloseButtonText = "Não",
                DefaultButton = ContentDialogButton.Close
            };

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
                Close();
        }
        finally
        {
            _exitConfirmOpen = false;
        }
    }

    private async Task InitializeVisionAsync()
    {
        if (!_shellReady)
            return;

        try
        {
            _landmarker = await Task.Run(() => new HandLandmarker(HandLandmarker.ResolveModelsDirectory()));

            var cameras = await CameraDeviceOption.EnumerateAsync();
            _suppressCameraEvents = true;
            CameraDeviceCombo.ItemsSource = cameras;
            CameraDeviceCombo.DisplayMemberPath = nameof(CameraDeviceOption.Name);

            if (cameras.Count > 0)
            {
                CameraDeviceCombo.SelectedItem = cameras[0];
                _suppressCameraEvents = false;
                await StartHandTrackingAsync();
            }
        }
        catch (Exception ex)
        {
            ShowNotice(ex is FileNotFoundException ? "MODELOS AUSENTES" : "CAMERA INDISPONIVEL");
        }
        finally
        {
            _suppressCameraEvents = false;
        }
    }

    private void OnDraw(ICanvasAnimatedControl sender, CanvasAnimatedDrawEventArgs args)
    {
        if (_settingsOpen)
            return;

        var mode = (ShellMode)Volatile.Read(ref _mode);
        var level = BitConverter.Int32BitsToSingle(Volatile.Read(ref _targetAudioBits));
        var hand = BitConverter.Int32BitsToSingle(Volatile.Read(ref _handPresenceBits));
        var handX = BitConverter.Int32BitsToSingle(Volatile.Read(ref _handNormXBits));
        var handY = BitConverter.Int32BitsToSingle(Volatile.Read(ref _handNormYBits));
        _mesh.Draw(
            args.DrawingSession,
            (float)sender.Size.Width,
            (float)sender.Size.Height,
            args.Timing.TotalTime.TotalSeconds,
            mode,
            level,
            hand,
            handX,
            handY);

        QueueBrowserPortalSync();
    }

    private async void OnToggleSettings(object sender, RoutedEventArgs args)
    {
        if (!_shellReady)
            return;

        if (_settingsOpen)
            await CloseSettingsAsync();
        else
            await OpenSettingsAsync();
    }

    private async Task OpenSettingsAsync()
    {
        if (_settingsOpen)
            return;

        _settingsOpen = true;
        _pinching = false;
        _captionOverride = null;
        _errorTimer.Stop();
        ClearHandHover();
        SetLevel(0);
        SetMode(ShellMode.Idle);

        await _client.SendAsync(new WireMessage { Type = WireMessageType.Cancel });
        await _client.SendAsync(new WireMessage { Type = WireMessageType.VoicePause });

        _visionTimer.Stop();
        _normalHand.Hide();
        CameraPanel.Visibility = Visibility.Collapsed;
        await _camera.StopAsync();

        Caption.Visibility = Visibility.Collapsed;
        Mesh.Visibility = Visibility.Collapsed;
        SettingsLayer.Visibility = Visibility.Visible;
        SettingsButton.Content = "\uE8BB"; // close
    }

    private async Task CloseSettingsAsync()
    {
        if (!_settingsOpen)
            return;

        if (_enrolling)
        {
            _enrolling = false;
            EnrollmentStartButton.IsEnabled = true;
            EnrollmentCommitButton.IsEnabled = false;
            EnrollmentProgressBar.Value = _wakeEnrolled ? EnrollmentProgressBar.Maximum : 0;
            UpdateEnrollmentLevel(0);
            EnrollmentStatusText.Text = _wakeEnrolled ? "Matricula ativa" : "Sem matricula";
            EnrollmentHintText.Text = "Matricula cancelada ao fechar.";
            await _client.SendAsync(new WireMessage { Type = WireMessageType.EnrollmentCancel });
        }

        if (_micCalibrating)
        {
            _micCalibrating = false;
            MicCalibrateStartButton.IsEnabled = true;
            MicCalibrateCancelButton.IsEnabled = false;
            MicCalibrateProgressBar.Value = 0;
            UpdateMicCalibrateLevel(0);
            MicCalibrateStatusText.Text = "Calibração cancelada";
            MicCalibrateHintText.Text = "Toque em CALIBRAR para tentar de novo.";
            await _client.SendAsync(new WireMessage { Type = WireMessageType.MicCalibrateCancel });
        }

        _settingsOpen = false;
        SettingsLayer.Visibility = Visibility.Collapsed;
        Caption.Visibility = Visibility.Visible;
        Mesh.Visibility = Visibility.Visible;
        SettingsButton.Content = "\uE713"; // settings

        await _client.SendAsync(new WireMessage { Type = WireMessageType.VoiceResume });
        CameraPanel.Visibility = _previewVisible ? Visibility.Visible : Visibility.Collapsed;
        await StartHandTrackingAsync();
        ApplyCaption();
    }

    private async void OnInputDeviceChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_suppressDeviceEvents || InputDeviceCombo.SelectedItem is not DeviceOption option)
            return;

        await _client.SendAsync(new WireMessage
        {
            Type = WireMessageType.SetInputDevice,
            DeviceId = option.Id
        });
    }

    private async void OnOutputDeviceChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_suppressDeviceEvents || OutputDeviceCombo.SelectedItem is not DeviceOption option)
            return;

        await _client.SendAsync(new WireMessage
        {
            Type = WireMessageType.SetOutputDevice,
            DeviceId = option.Id
        });
    }

    private async void OnWakeEngineChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_suppressDeviceEvents || WakeEngineCombo.SelectedItem is not WakeEngineOption option)
            return;

        await _client.SendAsync(new WireMessage
        {
            Type = WireMessageType.SetWakeEngine,
            WakeEngine = option.Id
        });
    }

    private async void OnMicCalibrateStart(object sender, RoutedEventArgs args)
    {
        _micCalibrating = true;
        MicCalibrateStartButton.IsEnabled = false;
        MicCalibrateCancelButton.IsEnabled = true;
        MicCalibrateProgressBar.Value = 0;
        MicCalibrateStatusText.Text = "Iniciando…";
        MicCalibrateHintText.Text = "Siga as instruções. O medidor mostra o volume ao vivo.";
        UpdateMicCalibrateLevel(0);
        await _client.SendAsync(new WireMessage { Type = WireMessageType.MicCalibrateStart });
    }

    private async void OnMicCalibrateCancel(object sender, RoutedEventArgs args)
    {
        await _client.SendAsync(new WireMessage { Type = WireMessageType.MicCalibrateCancel });
        _micCalibrating = false;
        MicCalibrateStartButton.IsEnabled = true;
        MicCalibrateCancelButton.IsEnabled = false;
        MicCalibrateStatusText.Text = "Calibração cancelada";
        MicCalibrateHintText.Text = "Toque em CALIBRAR para tentar de novo.";
        MicCalibrateProgressBar.Value = 0;
        UpdateMicCalibrateLevel(0);
    }

    private void ApplyMicCalibrateProgress(WireMessage message)
    {
        var step = message.State ?? "";
        var title = string.IsNullOrWhiteSpace(message.Text) ? "Calibração" : message.Text!;
        var hint = string.IsNullOrWhiteSpace(message.Message) ? "" : message.Message!;
        MicCalibrateStatusText.Text = title;
        if (!string.IsNullOrWhiteSpace(hint))
            MicCalibrateHintText.Text = hint;
        MicCalibrateProgressBar.Value = Math.Clamp(message.Value ?? 0, 0, 1);

        var done = string.Equals(step, WireMicCalibrateStep.Done, StringComparison.OrdinalIgnoreCase)
            || string.Equals(step, WireMicCalibrateStep.Failed, StringComparison.OrdinalIgnoreCase);
        if (done)
        {
            _micCalibrating = false;
            MicCalibrateStartButton.IsEnabled = true;
            MicCalibrateCancelButton.IsEnabled = false;
        }
        else
        {
            _micCalibrating = true;
            MicCalibrateStartButton.IsEnabled = false;
            MicCalibrateCancelButton.IsEnabled = true;
        }
    }

    private void UpdateMicCalibrateLevel(float level)
    {
        var width = Math.Clamp(level, 0, 1) * Math.Max(0, MicCalibratePanel.ActualWidth - 28);
        MicCalibrateLevelFill.Width = width;
    }

    private async void OnEnrollmentStart(object sender, RoutedEventArgs args)
    {
        _enrolling = true;
        EnrollmentStartButton.IsEnabled = false;
        EnrollmentCommitButton.IsEnabled = false;
        EnrollmentProgressBar.Value = 0;
        EnrollmentStatusText.Text = $"Ouvindo… diga {WakeEnrollmentDefaults.Phrase} (0/{WakeEnrollmentDefaults.TargetSamples})";
        EnrollmentHintText.Text = "Fale com clareza. A barra de baixo mostra o volume do microfone.";
        UpdateEnrollmentLevel(0);
        System.Diagnostics.Debug.WriteLine("App: EnrollmentStart enviado");
        await _client.SendAsync(new WireMessage { Type = WireMessageType.EnrollmentStart });
    }

    private async void OnEnrollmentCommit(object sender, RoutedEventArgs args)
    {
        EnrollmentHintText.Text = "Finalizando matricula…";
        await _client.SendAsync(new WireMessage { Type = WireMessageType.EnrollmentCommit });
    }

    private async void OnEnrollmentClear(object sender, RoutedEventArgs args)
    {
        _enrolling = false;
        EnrollmentStartButton.IsEnabled = true;
        EnrollmentCommitButton.IsEnabled = false;
        EnrollmentProgressBar.Value = 0;
        UpdateEnrollmentLevel(0);
        EnrollmentStatusText.Text = "Sem matricula";
        EnrollmentHintText.Text = $"Toque em MATRICULAR e diga {WakeEnrollmentDefaults.Phrase} varias vezes (ate {WakeEnrollmentDefaults.TargetSamples}).";
        await _client.SendAsync(new WireMessage { Type = WireMessageType.EnrollmentClear });
    }

    private async void OnCameraDeviceChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_suppressCameraEvents || CameraDeviceCombo.SelectedItem is not CameraDeviceOption)
            return;

        if (!_settingsOpen)
            await StartHandTrackingAsync();
    }

    private void OnTogglePreview(object sender, RoutedEventArgs args)
    {
        _previewVisible = !_previewVisible;
        PreviewToggleButton.Content = _previewVisible ? "OCULTAR" : "PREVIEW";
        // Preview só liga de fato ao fechar as configs (tracking retomado).
        if (!_settingsOpen)
            _ = StartHandTrackingAsync();
        else
            CameraPanel.Visibility = Visibility.Collapsed;
    }

    private void OnToggleFullScreen(object sender, RoutedEventArgs args) =>
        ToggleFullScreen();

    private async Task StartHandTrackingAsync()
    {
        if (!_shellReady || _settingsOpen || CameraDeviceCombo.SelectedItem is not CameraDeviceOption option)
            return;

        try
        {
            var target = _previewVisible ? CameraPreview : TrackingPreview;
            await _camera.StartAsync(option.Id, target, _mirrorPreview);
            CameraPanel.Visibility = _previewVisible ? Visibility.Visible : Visibility.Collapsed;
            _visionTimer.Start();
        }
        catch
        {
            ShowNotice("FALHA NA CAMERA");
            _previewVisible = false;
            PreviewToggleButton.Content = "PREVIEW";
            CameraPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void OnVisionTick(object? sender, object args)
    {
        if (_settingsOpen || !_camera.IsRunning || _landmarker is null)
            return;

        if (Interlocked.CompareExchange(ref _visionBusy, 1, 0) != 0)
            return;

        var frame = _camera.ConsumeLatestFrame();
        if (frame is null)
        {
            Interlocked.Exchange(ref _visionBusy, 0);
            return;
        }

        var landmarker = _landmarker;
        var mirror = _mirrorPreview;
        _ = Task.Run(() =>
        {
            HandFeatures raw;
            try
            {
                using (frame)
                    raw = landmarker.Detect(frame, mirror);
            }
            catch
            {
                Interlocked.Exchange(ref _visionBusy, 0);
                return;
            }

            var queued = DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    ApplyVisionFeatures(raw);
                }
                finally
                {
                    Interlocked.Exchange(ref _visionBusy, 0);
                }
            });

            if (!queued)
                Interlocked.Exchange(ref _visionBusy, 0);
        });
    }

    private void ApplyVisionFeatures(HandFeatures raw)
    {
        if (_settingsOpen)
            return;

        var features = _handSmoother.Update(raw);

        if (_previewVisible)
        {
            _normalHand.Update(
                features,
                CameraPanel.ActualWidth,
                CameraPanel.ActualHeight,
                uniformLetterbox: false,
                locked: features.Present);
        }
        else
        {
            _normalHand.Hide();
        }

        PublishHandHover(features);
        ApplyPinchPan(features);
    }

    private void PublishHandHover(HandFeatures features)
    {
        if (!features.Present)
        {
            ClearHandHover();
            return;
        }

        Volatile.Write(ref _handNormXBits, BitConverter.SingleToInt32Bits(Math.Clamp(features.CenterX, 0f, 1f)));
        Volatile.Write(ref _handNormYBits, BitConverter.SingleToInt32Bits(Math.Clamp(features.CenterY, 0f, 1f)));
        var strength = Math.Clamp(0.35f + features.PresenceScore * 0.65f, 0.35f, 1f);
        Volatile.Write(ref _handPresenceBits, BitConverter.SingleToInt32Bits(strength));
    }

    private void ApplyPinchPan(HandFeatures features)
    {
        if (!features.IsPinching)
        {
            if (_pinching)
            {
                _pinching = false;
                ApplyCaption();
            }

            _mesh.SetPanTarget(_meshPanX, _meshPanY);
            return;
        }

        if (!_pinching)
        {
            _pinching = true;
            _pinchAnchorX = features.CenterX;
            _pinchAnchorY = features.CenterY;
            _pinchPanBaseX = _meshPanX;
            _pinchPanBaseY = _meshPanY;
            ShowNotice("PINCA · ARRASTE A MALHA");
        }

        var scale = 1400f;
        _meshPanX = _pinchPanBaseX + (features.CenterX - _pinchAnchorX) * scale;
        _meshPanY = _pinchPanBaseY + (features.CenterY - _pinchAnchorY) * scale;
        _mesh.SetPanTarget(_meshPanX, _meshPanY);
    }

    private void ClearHandHover()
    {
        _handSmoother.Reset();
        Volatile.Write(ref _handPresenceBits, BitConverter.SingleToInt32Bits(0));
        _pinching = false;
        _mesh.SetPanTarget(_meshPanX, _meshPanY);
    }

    private void OnPipeMessage(WireMessage message)
    {
        DispatcherQueue.TryEnqueue(() => ApplyMessage(message));
    }

    private void ApplyMessage(WireMessage message)
    {
        // Durante matricula, Level alimenta o medidor mesmo com settings abertas.
        if (_settingsOpen
            && !_enrolling
            && message.Type is WireMessageType.State or WireMessageType.Level or WireMessageType.Error)
            return;

        if (_settingsOpen && _enrolling && message.Type is WireMessageType.State or WireMessageType.Error)
            return;

        switch (message.Type)
        {
            case WireMessageType.State:
                SetMode(message.State switch
                {
                    WireState.Armed => ShellMode.Armed,
                    WireState.Listening => ShellMode.Listening,
                    WireState.Thinking => ShellMode.Thinking,
                    WireState.Speaking => ShellMode.Speaking,
                    _ => ShellMode.Idle
                });
                if (message.State is WireState.Idle)
                    SetLevel(0);
                break;

            case WireMessageType.Level:
                SetLevel(message.Value ?? 0);
                if (_enrolling)
                    UpdateEnrollmentLevel(message.Value ?? 0);
                if (_micCalibrating)
                    UpdateMicCalibrateLevel(message.Value ?? 0);
                break;

            case WireMessageType.Error:
                ShowNotice(message.Message);
                SetMode(ShellMode.Idle);
                break;

            case WireMessageType.Devices:
                ApplyDevices(message);
                break;

            case WireMessageType.EnrollmentProgress:
                ApplyEnrollmentProgress(message);
                break;

            case WireMessageType.MicCalibrateProgress:
                ApplyMicCalibrateProgress(message);
                break;

            case WireMessageType.OnboardingPhase:
                ApplyOnboardingPhase(message);
                break;

            case WireMessageType.Transcript:
                if (!_shellReady && !string.IsNullOrWhiteSpace(message.Text))
                {
                    _onboardingCaption = message.Text;
                    ApplyCaption();
                }
                break;

            case WireMessageType.BrowserCommand:
                _ = HandleBrowserCommandAsync(message);
                break;

            case WireMessageType.MeshCommand:
                _ = HandleMeshCommandAsync(message);
                break;
        }
    }

    private async Task HandleBrowserCommandAsync(WireMessage message)
    {
        if (_browser is null)
        {
            await _client.SendAsync(new WireMessage
            {
                Type = WireMessageType.BrowserResult,
                RequestId = message.RequestId,
                Ok = false,
                Message = "Browser nao inicializado."
            });
            return;
        }

        var result = await _browser.ExecuteAsync(message);
        await _client.SendAsync(result);
    }

    private async Task HandleMeshCommandAsync(WireMessage message)
    {
        var action = message.Action ?? "";
        WireMessage result;
        try
        {
            if (string.Equals(action, WireMeshAction.ListEntities, StringComparison.OrdinalIgnoreCase))
            {
                result = new WireMessage
                {
                    Type = WireMessageType.MeshResult,
                    RequestId = message.RequestId,
                    Ok = true,
                    Message = _mesh.ListEntities()
                };
            }
            else if (string.Equals(action, WireMeshAction.CenterEntity, StringComparison.OrdinalIgnoreCase))
            {
                var query = message.Text ?? "";
                var ok = _mesh.TryCenterOnEntity(query, out var panX, out var panY, out var status);
                if (ok)
                {
                    _meshPanX = panX;
                    _meshPanY = panY;
                    QueueBrowserPortalSync();
                }

                result = new WireMessage
                {
                    Type = WireMessageType.MeshResult,
                    RequestId = message.RequestId,
                    Ok = ok,
                    Message = status
                };
            }
            else
            {
                result = new WireMessage
                {
                    Type = WireMessageType.MeshResult,
                    RequestId = message.RequestId,
                    Ok = false,
                    Message = $"Acao de mesh desconhecida: {action}"
                };
            }
        }
        catch (Exception ex)
        {
            result = new WireMessage
            {
                Type = WireMessageType.MeshResult,
                RequestId = message.RequestId,
                Ok = false,
                Message = $"Mesh erro: {ex.Message}"
            };
        }

        await _client.SendAsync(result);
    }

    private void ApplyOnboardingPhase(WireMessage message)
    {
        var phase = message.State ?? "";
        _onboardingCaption = string.IsNullOrWhiteSpace(message.Text) ? phase : message.Text;

        if (string.Equals(phase, WireOnboardingPhase.WelcomeVisual, StringComparison.OrdinalIgnoreCase))
        {
            ApplyShellLock(ready: false);
            if (!_welcomeStarted)
            {
                _welcomeStarted = true;
                _mesh.StartWelcomeIntro();
            }

            ApplyCaption();
            return;
        }

        if (string.Equals(phase, WireOnboardingPhase.Ready, StringComparison.OrdinalIgnoreCase))
        {
            if (!_welcomeStarted)
                _mesh.SkipWelcomeIntro();

            _onboardingCaption = null;
            ApplyShellLock(ready: true);
            ApplyCaption();
            _ = InitializeVisionAsync();
            return;
        }

        ApplyShellLock(ready: false);
        ApplyCaption();
    }

    private void ApplyDevices(WireMessage message)
    {
        _suppressDeviceEvents = true;
        try
        {
            BindDevices(InputDeviceCombo, message.InputDevices, message.SelectedInputId);
            BindDevices(OutputDeviceCombo, message.OutputDevices, message.SelectedOutputId);
            BindWakeEngines(message.AvailableWakeEngines, message.WakeEngine);
            _wakeEnrolled = message.WakeEnrolled == true;
            if (!_enrolling)
            {
                EnrollmentStatusText.Text = _wakeEnrolled ? "Matricula ativa" : "Sem matricula";
                EnrollmentHintText.Text = _wakeEnrolled
                    ? "Pode apagar e rematricular quando quiser."
                    : $"Toque em MATRICULAR e diga {WakeEnrollmentDefaults.Phrase} varias vezes (ate {WakeEnrollmentDefaults.TargetSamples}).";
                EnrollmentProgressBar.Value = _wakeEnrolled ? EnrollmentProgressBar.Maximum : 0;
            }

            EnrollmentClearButton.IsEnabled = _wakeEnrolled || _enrolling;
        }
        finally
        {
            _suppressDeviceEvents = false;
        }
    }

    private void ApplyEnrollmentProgress(WireMessage message)
    {
        var status = message.Text ?? "";
        if (!string.IsNullOrWhiteSpace(message.Message))
            status = $"{status} — {message.Message}";

        EnrollmentStatusText.Text = status;
        System.Diagnostics.Debug.WriteLine($"App: EnrollmentProgress value={message.Value} text={message.Text} msg={message.Message}");

        if (string.Equals(message.Text, "Matricula concluida", StringComparison.OrdinalIgnoreCase))
        {
            _enrolling = false;
            _wakeEnrolled = true;
            EnrollmentStartButton.IsEnabled = true;
            EnrollmentCommitButton.IsEnabled = false;
            EnrollmentProgressBar.Value = EnrollmentProgressBar.Maximum;
            EnrollmentHintText.Text = $"Pronto. Feche as configs e diga {WakeEnrollmentDefaults.Phrase} para ativar.";
            UpdateEnrollmentLevel(0);
            if (!_shellReady)
            {
                _onboardingCaption = "Matricula concluida";
                ApplyCaption();
            }

            return;
        }

        if (!_shellReady && !string.IsNullOrWhiteSpace(message.Text))
        {
            _onboardingCaption = message.Text;
            ApplyCaption();
        }

        if (message.Value is < 0)
        {
            _enrolling = false;
            EnrollmentStartButton.IsEnabled = true;
            EnrollmentCommitButton.IsEnabled = false;
            EnrollmentProgressBar.Value = _wakeEnrolled ? EnrollmentProgressBar.Maximum : 0;
            EnrollmentStatusText.Text = string.IsNullOrWhiteSpace(message.Text)
                ? (_wakeEnrolled ? "Matricula ativa" : "Sem matricula")
                : message.Text;
            EnrollmentHintText.Text = _wakeEnrolled
                ? "Pode apagar e rematricular quando quiser."
                : $"Toque em MATRICULAR e diga {WakeEnrollmentDefaults.Phrase} varias vezes (ate {WakeEnrollmentDefaults.TargetSamples}).";
            UpdateEnrollmentLevel(0);
            return;
        }

        var count = (int)(message.Value ?? 0);
        EnrollmentProgressBar.Value = count;
        EnrollmentCommitButton.IsEnabled = _enrolling && count >= WakeEnrollmentDefaults.MinimumSamples;
        EnrollmentStartButton.IsEnabled = !_enrolling;
        EnrollmentHintText.Text = string.IsNullOrWhiteSpace(message.Message)
            ? (count >= WakeEnrollmentDefaults.MinimumSamples
                ? $"Amostra ok. Pode CONCLUIR ou continuar ate {WakeEnrollmentDefaults.TargetSamples}."
                : $"Ouvindo… diga {WakeEnrollmentDefaults.Phrase} com clareza.")
            : message.Message!;
    }

    private void UpdateEnrollmentLevel(float level)
    {
        var width = EnrollmentPanel.ActualWidth;
        if (width < 8)
            width = 400;
        EnrollmentLevelFill.Width = Math.Clamp(level, 0, 1) * Math.Max(0, width - 28);
    }

    private static void BindDevices(ComboBox combo, AudioDeviceInfo[]? devices, string? selectedId)
    {
        var options = (devices ?? [])
            .Select(device => new DeviceOption(device.Id, device.Name))
            .ToList();

        combo.ItemsSource = options;
        combo.DisplayMemberPath = nameof(DeviceOption.Name);

        if (options.Count == 0)
        {
            combo.SelectedItem = null;
            return;
        }

        combo.SelectedItem =
            options.FirstOrDefault(option => option.Id == selectedId)
            ?? options[0];
    }

    private void BindWakeEngines(string[]? engines, string? selectedId)
    {
        var options = (engines is { Length: > 0 } ? engines : ["enrolled", "onnx", "whisper"])
            .Select(id => new WakeEngineOption(id, WakeEngineLabel(id)))
            .ToList();

        WakeEngineCombo.ItemsSource = options;
        WakeEngineCombo.DisplayMemberPath = nameof(WakeEngineOption.Name);
        WakeEngineCombo.SelectedItem =
            options.FirstOrDefault(option =>
                string.Equals(option.Id, selectedId, StringComparison.OrdinalIgnoreCase))
            ?? options[0];
    }

    private static string WakeEngineLabel(string id) =>
        string.Equals(id, "whisper", StringComparison.OrdinalIgnoreCase)
            ? "Whisper (local)"
            : string.Equals(id, "onnx", StringComparison.OrdinalIgnoreCase)
                ? "ONNX (local)"
                : $"Matriculado ({WakeEnrollmentDefaults.Phrase})";

    private void ShowNotice(string? text)
    {
        _captionOverride = string.IsNullOrWhiteSpace(text) ? "ERRO" : text;
        _errorTimer.Stop();
        _errorTimer.Start();
        ApplyCaption();
    }

    private void SetMode(ShellMode mode)
    {
        if (mode != ShellMode.Idle)
        {
            _captionOverride = null;
            _errorTimer.Stop();
        }

        Volatile.Write(ref _mode, (int)mode);
        _atmosphere.NotifyShellMode(mode);
        ApplyCaption();
    }

    private void SetLevel(float level)
    {
        Volatile.Write(ref _targetAudioBits, BitConverter.SingleToInt32Bits(Math.Clamp(level, 0, 1)));
    }

    private void ApplyCaption()
    {
        if (!string.IsNullOrWhiteSpace(_captionOverride))
        {
            Caption.Text = _captionOverride.ToUpperInvariant();
            return;
        }

        if (!_shellReady && !string.IsNullOrWhiteSpace(_onboardingCaption))
        {
            Caption.Text = _onboardingCaption.ToUpperInvariant();
            return;
        }

        Caption.Text = (ShellMode)Volatile.Read(ref _mode) switch
        {
            ShellMode.Armed => "A POSTOS",
            ShellMode.Listening => "OUVINDO",
            ShellMode.Thinking => "PENSANDO",
            ShellMode.Speaking => "FALANDO",
            _ => "OCIOSO"
        };
    }

    private async void OnClosed(object sender, WindowEventArgs args)
    {
        _lifetime.Cancel();
        _visionTimer.Stop();
        _atmosphere.Dispose();
        if (_settingsOpen)
            await _client.SendAsync(new WireMessage { Type = WireMessageType.VoiceResume });
        await _camera.DisposeAsync();
        _landmarker?.Dispose();
    }

    private sealed record DeviceOption(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    private sealed record WakeEngineOption(string Id, string Name)
    {
        public override string ToString() => Name;
    }
}

internal sealed class HandOverlayVisual
{
    private static readonly Color Green = Color.FromArgb(255, 40, 220, 100);

    private readonly Rectangle _box = new()
    {
        StrokeThickness = 3,
        RadiusX = 4,
        RadiusY = 4,
        Visibility = Visibility.Collapsed
    };

    private readonly TextBlock _label = new()
    {
        Text = "MAO",
        FontSize = 12,
        CharacterSpacing = 120,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = new SolidColorBrush(Green),
        Visibility = Visibility.Collapsed
    };

    public void Attach(Canvas canvas)
    {
        canvas.Children.Add(_box);
        canvas.Children.Add(_label);
    }

    public void Hide()
    {
        _box.Visibility = Visibility.Collapsed;
        _label.Visibility = Visibility.Collapsed;
    }

    public void Update(
        HandFeatures features,
        double hostWidth,
        double hostHeight,
        bool uniformLetterbox,
        bool locked)
    {
        if (!features.Present || hostWidth <= 0 || hostHeight <= 0)
        {
            Hide();
            return;
        }

        double left;
        double top;
        double boxW;
        double boxH;

        if (uniformLetterbox)
        {
            var mapped = HandFeatureExtractor.MapToUniformHost(features, hostWidth, hostHeight);
            if (mapped is null)
            {
                Hide();
                return;
            }

            (left, top, boxW, boxH) = mapped.Value;
        }
        else
        {
            var bounds = HandFeatureExtractor.TryBounds(features);
            if (bounds is null)
            {
                Hide();
                return;
            }

            var (x, y, w, h) = bounds.Value;
            left = x * hostWidth;
            top = y * hostHeight;
            boxW = Math.Max(24, w * hostWidth);
            boxH = Math.Max(24, h * hostHeight);
        }

        _box.Stroke = new SolidColorBrush(Green);
        _box.Fill = new SolidColorBrush(Color.FromArgb(40, 40, 220, 100));
        Canvas.SetLeft(_box, left);
        Canvas.SetTop(_box, top);
        _box.Width = boxW;
        _box.Height = boxH;
        _box.Visibility = Visibility.Visible;

        _label.Text = features.IsPinching ? "PINCA" : locked ? "MAO" : "MAO?";
        _label.Foreground = new SolidColorBrush(Green);
        Canvas.SetLeft(_label, left);
        Canvas.SetTop(_label, Math.Max(0, top - 22));
        _label.Visibility = Visibility.Visible;
    }
}
