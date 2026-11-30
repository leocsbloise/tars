using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Tars.Voice.Dsp;

namespace Tars.Voice.Wake;

/// <summary>Stream contínuo WASAPI → frames PCM 16 kHz mono.</summary>
internal sealed class MicFrameSource : IAudioFrameSource, IAsyncDisposable
{
    private static readonly WaveFormat Format = new(16000, 16, 1);

    private readonly string? _deviceId;
    private readonly IAudioPreprocessor? _preprocessor;
    private readonly CancellationTokenSource _lifetime = new();
    private WasapiRecorder? _recorder;
    private IAsyncEnumerator<AudioBuffer>? _enumerator;
    private byte[] _carry = [];
    private int _carryLength;
    private bool _started;

    public MicFrameSource(string? deviceId, IAudioPreprocessor? preprocessor = null)
    {
        _deviceId = deviceId;
        _preprocessor = preprocessor;
    }

    public int SampleRate => 16000;

    public Action<float>? OnLevel { get; set; }

    public async ValueTask<bool> TryReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (buffer.Length == 0)
            return false;

        EnsureStarted();

        var written = 0;
        while (written < buffer.Length)
        {
            if (_carryLength > 0)
            {
                var take = Math.Min(_carryLength, buffer.Length - written);
                _carry.AsSpan(0, take).CopyTo(buffer.Span[written..]);
                written += take;
                if (take < _carryLength)
                    Buffer.BlockCopy(_carry, take, _carry, 0, _carryLength - take);
                _carryLength -= take;
                continue;
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            if (_enumerator is null)
                return written > 0;

            bool moved;
            try
            {
                moved = await _enumerator.MoveNextAsync().AsTask().WaitAsync(linked.Token);
            }
            catch (OperationCanceledException)
            {
                return written > 0;
            }

            if (!moved)
                return written > 0;

            var raw = _enumerator.Current.Data.Span;
            var samples = raw.ToArray();
            if (_preprocessor is not null && samples.Length >= 2)
            {
                var pcm = MemoryMarshal.Cast<byte, short>(samples.AsSpan());
                _preprocessor.Process(pcm, Format.SampleRate);
            }

            OnLevel?.Invoke(AudioLevel.FromPcm16(samples));

            var need = buffer.Length - written;
            if (samples.Length <= need)
            {
                samples.CopyTo(buffer.Span[written..]);
                written += samples.Length;
            }
            else
            {
                samples.AsSpan(0, need).CopyTo(buffer.Span[written..]);
                written += need;
                var rest = samples.Length - need;
                if (_carry.Length < rest)
                    _carry = new byte[rest];
                samples.AsSpan(need).CopyTo(_carry);
                _carryLength = rest;
            }
        }

        return true;
    }

    private void EnsureStarted()
    {
        if (_started)
            return;

        _started = true;
        using var device = AudioDevices.ResolveCapture(_deviceId);
        var builder = new WasapiRecorderBuilder().WithFormat(Format);
        if (device is not null)
            builder = builder.WithDevice(device);

        _recorder = builder.Build();
        _enumerator = _recorder.CaptureAsync(_lifetime.Token).GetAsyncEnumerator(_lifetime.Token);
    }

    public async ValueTask DisposeAsync()
    {
        await _lifetime.CancelAsync();
        if (_enumerator is not null)
            await _enumerator.DisposeAsync();
        if (_recorder is not null)
            await _recorder.DisposeAsync();
        _lifetime.Dispose();
    }
}
