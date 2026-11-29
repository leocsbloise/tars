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
using Windows.UI;

namespace Tars.App;

public sealed partial class MainWindow : Window
{
    private readonly SpacetimeMesh _mesh = new();
    private readonly TarsPipeClient _client = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _errorTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _visionTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly CameraSession _camera = new();
    private readonly HandOverlayVisual _normalHand = new();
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
    private bool _holdingMic;
    private bool _suppressDeviceEvents;
    private bool _suppressCameraEvents;
    private bool _previewVisible;
    private bool _mirrorPreview = true;
    private bool _visionBusy;
    private string? _captionOverride;

    public MainWindow()
    {
        InitializeComponent();

        SystemBackdrop = null;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.Maximize();

        _normalHand.Attach(HandOverlay);

        _client.MessageReceived += OnPipeMessage;
        _errorTimer.Tick += (_, _) =>
        {
            _errorTimer.Stop();
            _captionOverride = null;
            ApplyCaption();
        };
        _visionTimer.Tick += OnVisionTick;

        MicButton.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnMicPressed), true);
        MicButton.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnMicReleased), true);
        MicButton.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnMicReleased), true);
        MicButton.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnMicReleased), true);

        Closed += OnClosed;
        _ = InitializeVisionAsync();
        _ = _client.RunAsync(_lifetime.Token);
    }

    private async Task InitializeVisionAsync()
    {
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
    }

    private async void OnMicPressed(object sender, PointerRoutedEventArgs args)
    {
        if (_holdingMic)
            return;

        _holdingMic = true;
        MicButton.CapturePointer(args.Pointer);
        SetMode(ShellMode.Listening);
        if (!await _client.SendAsync(new WireMessage { Type = WireMessageType.ListenStart }))
        {
            _holdingMic = false;
            MicButton.ReleasePointerCaptures();
            ShowNotice("SEM CONEXAO");
            SetMode(ShellMode.Idle);
        }

        args.Handled = true;
    }

    private async void OnMicReleased(object sender, PointerRoutedEventArgs args)
    {
        if (!_holdingMic)
            return;

        _holdingMic = false;
        MicButton.ReleasePointerCaptures();
        if (!await _client.SendAsync(new WireMessage { Type = WireMessageType.ListenStop }))
            SetMode(ShellMode.Idle);

        args.Handled = true;
    }

    private async void OnInterrupt(object sender, RoutedEventArgs args)
    {
        _holdingMic = false;
        _captionOverride = null;
        _errorTimer.Stop();
        SetLevel(0);
        SetMode(ShellMode.Idle);
        await _client.SendAsync(new WireMessage { Type = WireMessageType.Cancel });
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

    private async void OnCameraDeviceChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_suppressCameraEvents || CameraDeviceCombo.SelectedItem is not CameraDeviceOption)
            return;

        await StartHandTrackingAsync();
    }

    private async void OnTogglePreview(object sender, RoutedEventArgs args)
    {
        _previewVisible = !_previewVisible;
        PreviewToggleButton.Content = _previewVisible ? "OCULTAR" : "PREVIEW";
        CameraPanel.Visibility = _previewVisible ? Visibility.Visible : Visibility.Collapsed;
        await StartHandTrackingAsync();
    }

    private async Task StartHandTrackingAsync()
    {
        if (CameraDeviceCombo.SelectedItem is not CameraDeviceOption option)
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

    private async void OnVisionTick(object? sender, object args)
    {
        if (_visionBusy || !_camera.IsRunning || _landmarker is null)
            return;

        _visionBusy = true;
        try
        {
            using var frame = _camera.ConsumeLatestFrame();
            if (frame is null)
                return;

            var features = _landmarker.Detect(frame, _mirrorPreview);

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
        finally
        {
            _visionBusy = false;
        }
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
                break;

            case WireMessageType.Error:
                ShowNotice(message.Message);
                SetMode(ShellMode.Idle);
                break;

            case WireMessageType.Devices:
                ApplyDevices(message);
                break;
        }
    }

    private void ApplyDevices(WireMessage message)
    {
        _suppressDeviceEvents = true;
        try
        {
            BindDevices(InputDeviceCombo, message.InputDevices, message.SelectedInputId);
            BindDevices(OutputDeviceCombo, message.OutputDevices, message.SelectedOutputId);
        }
        finally
        {
            _suppressDeviceEvents = false;
        }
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
        ApplyCaption();
        ApplyButtons(mode);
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

        Caption.Text = (ShellMode)Volatile.Read(ref _mode) switch
        {
            ShellMode.Armed => "A POSTOS",
            ShellMode.Listening => "OUVINDO",
            ShellMode.Thinking => "PENSANDO",
            ShellMode.Speaking => "FALANDO",
            _ => "OCIOSO"
        };
    }

    private void ApplyButtons(ShellMode mode)
    {
        var activeBorder = (Brush)Application.Current.Resources["GhostActiveBorderBrush"];
        var activeFill = (Brush)Application.Current.Resources["GhostActiveFillBrush"];
        var idleBorder = (Brush)Application.Current.Resources["GhostBorderBrush"];

        MicButton.BorderBrush = mode is ShellMode.Listening or ShellMode.Armed ? activeBorder : idleBorder;
        MicButton.Background = mode == ShellMode.Listening
            ? activeFill
            : mode == ShellMode.Armed
                ? new SolidColorBrush(Color.FromArgb(40, 180, 200, 220))
                : new SolidColorBrush(Colors.Transparent);
        StopButton.BorderBrush = mode is ShellMode.Speaking or ShellMode.Thinking ? activeBorder : idleBorder;
        StopButton.Background = mode is ShellMode.Speaking or ShellMode.Thinking ? activeFill : new SolidColorBrush(Colors.Transparent);
    }

    private async void OnClosed(object sender, WindowEventArgs args)
    {
        _lifetime.Cancel();
        _visionTimer.Stop();
        await _camera.DisposeAsync();
        _landmarker?.Dispose();
    }

    private sealed record DeviceOption(string Id, string Name)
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
