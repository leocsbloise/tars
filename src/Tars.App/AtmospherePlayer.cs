using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace Tars.App;

/// <summary>
/// Cama musical em idle.
/// Toggle off→on reinicia do zero; fim da faixa reinicia; duck usa fade out/in.
/// </summary>
internal sealed class AtmospherePlayer : IDisposable
{
    private static readonly TimeSpan FadeOutDuration = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan FadeInDuration = TimeSpan.FromMilliseconds(700);
    private const int FadeSteps = 18;

    private readonly MediaPlayer _player = new();
    private readonly object _gate = new();
    private CancellationTokenSource? _fadeCts;
    private string _trackPath = "";
    private double _idleVolume = 0.18;
    private bool _enabled;
    private bool _shellReady;
    private bool _ducked = true;
    private bool _sourceReady;
    private bool _disposed;
    private bool _restartFromStart;
    private bool? _lastShouldPlay;

    public AtmospherePlayer()
    {
        _player.Volume = 0;
        _player.IsLoopingEnabled = true;
        _player.AudioCategory = MediaPlayerAudioCategory.Media;
        _player.CommandManager.IsEnabled = false;
        // Alguns MP3 ignoram IsLoopingEnabled — reforça reinício no fim.
        _player.MediaEnded += OnMediaEnded;
    }

    public bool Enabled
    {
        get { lock (_gate) return _enabled; }
    }

    public void ApplySettings(AtmosphereSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            _idleVolume = Math.Clamp(settings.Volume, 0.05, 0.45);
            var wasEnabled = _enabled;
            _enabled = settings.Enabled;
            if (_enabled && !wasEnabled)
                _restartFromStart = true;

            var path = settings.TrackPath?.Trim() ?? "";
            if (!string.Equals(_trackPath, path, StringComparison.OrdinalIgnoreCase))
            {
                _trackPath = path;
                _sourceReady = false;
                _restartFromStart = true;
                _ = LoadTrackAsync(path);
            }

            ApplyPlaybackUnlocked();
        }
    }

    public void SetShellReady(bool ready)
    {
        lock (_gate)
        {
            _shellReady = ready;
            ApplyPlaybackUnlocked();
        }
    }

    public void NotifyShellMode(ShellMode mode)
    {
        lock (_gate)
        {
            _ducked = mode != ShellMode.Idle;
            ApplyPlaybackUnlocked();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _enabled = false;
            CancelFadeUnlocked();
            try
            {
                _player.MediaEnded -= OnMediaEnded;
                _player.Pause();
                _player.Source = null;
            }
            catch
            {
                // ignore
            }

            _player.Dispose();
        }
    }

    private void OnMediaEnded(MediaPlayer sender, object args)
    {
        lock (_gate)
        {
            if (_disposed || !_enabled || !_shellReady || _ducked || !_sourceReady)
                return;

            try
            {
                _player.PlaybackSession.Position = TimeSpan.Zero;
                _player.Volume = _idleVolume;
                _player.Play();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Atmosphere: reinício no fim falhou ({ex.Message})");
            }
        }
    }

    private async Task LoadTrackAsync(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                lock (_gate)
                {
                    _sourceReady = false;
                    _player.Source = null;
                    ApplyPlaybackUnlocked();
                }
                return;
            }

            var file = await StorageFile.GetFileFromPathAsync(path);
            lock (_gate)
            {
                if (_disposed || !string.Equals(_trackPath, path, StringComparison.OrdinalIgnoreCase))
                    return;

                _player.Source = MediaSource.CreateFromStorageFile(file);
                _sourceReady = true;
                ApplyPlaybackUnlocked();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Atmosphere: falha ao carregar track ({ex.Message})");
            lock (_gate)
            {
                _sourceReady = false;
                ApplyPlaybackUnlocked();
            }
        }
    }

    private void ApplyPlaybackUnlocked()
    {
        if (_disposed)
            return;

        var shouldPlay = _enabled && _shellReady && _sourceReady && !_ducked;
        var fromStart = _restartFromStart;
        if (shouldPlay == _lastShouldPlay && !fromStart)
            return;

        _lastShouldPlay = shouldPlay;
        _restartFromStart = false;
        CancelFadeUnlocked();
        var cts = new CancellationTokenSource();
        _fadeCts = cts;
        _ = TransitionAsync(shouldPlay, fromStart, cts.Token);
    }

    private void CancelFadeUnlocked()
    {
        try
        {
            _fadeCts?.Cancel();
            _fadeCts?.Dispose();
        }
        catch
        {
            // ignore
        }

        _fadeCts = null;
    }

    private async Task TransitionAsync(bool shouldPlay, bool fromStart, CancellationToken cancellationToken)
    {
        try
        {
            if (!shouldPlay)
            {
                await FadeVolumeAsync(0, FadeOutDuration, cancellationToken);
                lock (_gate)
                {
                    if (_disposed || cancellationToken.IsCancellationRequested)
                        return;
                    if (_player.PlaybackSession.PlaybackState is MediaPlaybackState.Playing)
                        _player.Pause();
                    // Próximo ON (toggle) começa do zero.
                    if (!_enabled)
                        _player.PlaybackSession.Position = TimeSpan.Zero;
                }

                return;
            }

            lock (_gate)
            {
                if (_disposed || cancellationToken.IsCancellationRequested)
                    return;

                if (fromStart)
                    _player.PlaybackSession.Position = TimeSpan.Zero;

                _player.Volume = 0;
                if (_player.PlaybackSession.PlaybackState is not MediaPlaybackState.Playing)
                    _player.Play();
            }

            await FadeVolumeAsync(_idleVolume, FadeInDuration, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // fade substituído
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Atmosphere: transição falhou ({ex.Message})");
        }
    }

    private async Task FadeVolumeAsync(double target, TimeSpan duration, CancellationToken cancellationToken)
    {
        double start;
        lock (_gate)
        {
            if (_disposed)
                return;
            start = _player.Volume;
        }

        if (duration <= TimeSpan.Zero || Math.Abs(start - target) < 0.001)
        {
            lock (_gate)
            {
                if (!_disposed)
                    _player.Volume = target;
            }
            return;
        }

        var stepDelay = TimeSpan.FromMilliseconds(Math.Max(10, duration.TotalMilliseconds / FadeSteps));
        for (var i = 1; i <= FadeSteps; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var t = i / (double)FadeSteps;
            var volume = start + (target - start) * t;
            lock (_gate)
            {
                if (_disposed)
                    return;
                _player.Volume = volume;
            }

            await Task.Delay(stepDelay, cancellationToken);
        }

        lock (_gate)
        {
            if (!_disposed)
                _player.Volume = target;
        }
    }
}
