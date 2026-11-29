using Microsoft.UI.Xaml.Controls;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;

namespace Tars.App.Vision;

internal sealed class CameraSession : IAsyncDisposable
{
    private MediaCapture? _capture;
    private MediaPlayer? _player;
    private MediaFrameReader? _reader;
    private MediaPlayerElement? _preview;
    private SoftwareBitmap? _latestFrame;
    private string? _deviceId;
    private bool _running;
    private readonly object _frameLock = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string? DeviceId => _deviceId;

    public bool IsRunning => _running;

    public async Task StartAsync(string deviceId, MediaPlayerElement preview, bool mirror)
    {
        await _gate.WaitAsync();
        try
        {
            if (_running && _deviceId == deviceId && _capture is not null)
            {
                preview.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
                preview.RenderTransform = mirror
                    ? new Microsoft.UI.Xaml.Media.ScaleTransform { ScaleX = -1 }
                    : null;
                return;
            }

            await StopCoreAsync();

            var capture = new MediaCapture();
            var settings = new MediaCaptureInitializationSettings
            {
                VideoDeviceId = deviceId,
                StreamingCaptureMode = StreamingCaptureMode.Video,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu
            };

            await capture.InitializeAsync(settings);

            var frameSource =
                FindSource(capture, MediaStreamType.VideoPreview)
                ?? FindSource(capture, MediaStreamType.VideoRecord)
                ?? throw new InvalidOperationException("Nenhuma fonte de video.");

            var player = new MediaPlayer
            {
                RealTimePlayback = true,
                AutoPlay = false,
                Source = MediaSource.CreateFromMediaFrameSource(frameSource)
            };

            preview.SetMediaPlayer(player);
            preview.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            preview.RenderTransform = mirror
                ? new Microsoft.UI.Xaml.Media.ScaleTransform { ScaleX = -1 }
                : null;
            player.Play();

            var reader = await capture.CreateFrameReaderAsync(frameSource, MediaEncodingSubtypes.Bgra8);
            reader.FrameArrived += OnFrameArrived;
            var status = await reader.StartAsync();
            if (status != MediaFrameReaderStartStatus.Success)
                throw new InvalidOperationException($"Frame reader: {status}");

            _capture = capture;
            _player = player;
            _reader = reader;
            _preview = preview;
            _deviceId = deviceId;
            _running = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public SoftwareBitmap? ConsumeLatestFrame()
    {
        lock (_frameLock)
        {
            var frame = _latestFrame;
            _latestFrame = null;
            return frame;
        }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await StopCoreAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void OnFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        using var reference = sender.TryAcquireLatestFrame();
        var bitmap = reference?.VideoMediaFrame?.SoftwareBitmap;
        if (bitmap is null)
            return;

        SoftwareBitmap copy;
        try
        {
            copy = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
        }
        catch
        {
            return;
        }

        lock (_frameLock)
        {
            _latestFrame?.Dispose();
            _latestFrame = copy;
        }
    }

    private static MediaFrameSource? FindSource(MediaCapture capture, MediaStreamType streamType) =>
        capture.FrameSources.Values.FirstOrDefault(source =>
            source.Info.MediaStreamType == streamType
            && source.Info.SourceKind == MediaFrameSourceKind.Color);

    private async Task StopCoreAsync()
    {
        _running = false;

        if (_reader is not null)
        {
            _reader.FrameArrived -= OnFrameArrived;
            try
            {
                await _reader.StopAsync();
            }
            catch
            {
            }

            _reader.Dispose();
            _reader = null;
        }

        if (_player is not null)
        {
            _player.Pause();
            _player.Source = null;
            _player.Dispose();
            _player = null;
        }

        if (_preview is not null)
            _preview.SetMediaPlayer(null);

        _capture?.Dispose();
        _capture = null;
        _preview = null;
        _deviceId = null;

        lock (_frameLock)
        {
            _latestFrame?.Dispose();
            _latestFrame = null;
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
