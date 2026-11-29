using Tars.Protocol;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Tars.App;

public sealed partial class MainWindow : Window
{
    private readonly SpacetimeMesh _mesh = new();
    private readonly TarsPipeClient _client = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _errorTimer = new() { Interval = TimeSpan.FromSeconds(4) };

    private int _mode;
    private int _targetAudioBits;
    private bool _holdingMic;
    private bool _suppressDeviceEvents;
    private string? _captionOverride;

    public MainWindow()
    {
        InitializeComponent();
        SystemBackdrop = null;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.Maximize();

        _client.MessageReceived += OnPipeMessage;
        _errorTimer.Tick += (_, _) =>
        {
            _errorTimer.Stop();
            _captionOverride = null;
            ApplyCaption();
        };

        MicButton.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnMicPressed), true);
        MicButton.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnMicReleased), true);
        MicButton.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnMicReleased), true);
        MicButton.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnMicReleased), true);

        Closed += (_, _) => _lifetime.Cancel();
        _ = _client.RunAsync(_lifetime.Token);
    }

    private void OnDraw(ICanvasAnimatedControl sender, CanvasAnimatedDrawEventArgs args)
    {
        var mode = (ShellMode)Volatile.Read(ref _mode);
        var level = BitConverter.Int32BitsToSingle(Volatile.Read(ref _targetAudioBits));
        _mesh.Draw(
            args.DrawingSession,
            (float)sender.Size.Width,
            (float)sender.Size.Height,
            args.Timing.TotalTime.TotalSeconds,
            mode,
            level);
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
                ? new SolidColorBrush(Windows.UI.Color.FromArgb(40, 180, 200, 220))
                : new SolidColorBrush(Colors.Transparent);
        StopButton.BorderBrush = mode is ShellMode.Speaking or ShellMode.Thinking ? activeBorder : idleBorder;
        StopButton.Background = mode is ShellMode.Speaking or ShellMode.Thinking ? activeFill : new SolidColorBrush(Colors.Transparent);
    }

    private sealed record DeviceOption(string Id, string Name)
    {
        public override string ToString() => Name;
    }
}
