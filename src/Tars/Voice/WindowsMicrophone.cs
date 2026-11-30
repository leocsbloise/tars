using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Tars.Voice.Dsp;

namespace Tars;

internal sealed class WindowsMicrophone : IAudioCapture
{
    private static readonly TimeSpan EndSilence = TimeSpan.FromMilliseconds(1000);
    private static readonly WaveFormat RecognitionFormat = new(16000, 16, 1);

    private const float SpeechThreshold = 0.10f;
    private const float SilenceThreshold = 0.045f;
    private const int MinimumSpeechBytes = 6400;

    private readonly IAudioPreprocessor? _preprocessor;
    private string? _deviceId;

    public WindowsMicrophone(IAudioPreprocessor? preprocessor = null)
    {
        _preprocessor = preprocessor;
    }

    public void SetDeviceId(string? deviceId) =>
        _deviceId = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId;

    public Task<Stream> CaptureUntilReleaseAsync(CancellationToken cancellationToken = default, Action<float>? onLevel = null)
    {
        return CaptureCoreAsync(
            cancellationToken,
            onLevel,
            waitForSpeech: false,
            endOnSilence: false,
            endSilence: EndSilence);
    }

    public Task<Stream> CaptureUtteranceAsync(
        CancellationToken cancellationToken = default,
        Action<float>? onLevel = null,
        bool waitForSpeech = false,
        TimeSpan? endSilence = null)
    {
        return CaptureCoreAsync(
            cancellationToken,
            onLevel,
            waitForSpeech,
            endOnSilence: true,
            endSilence: endSilence ?? EndSilence);
    }

    private async Task<Stream> CaptureCoreAsync(
        CancellationToken cancellationToken,
        Action<float>? onLevel,
        bool waitForSpeech,
        bool endOnSilence,
        TimeSpan endSilence)
    {
        using var device = AudioDevices.ResolveCapture(_deviceId);
        var builder = new WasapiRecorderBuilder().WithFormat(RecognitionFormat);
        if (device is not null)
            builder = builder.WithDevice(device);

        using var recorder = builder.Build();

        var destination = new MemoryStream();
        var levelClock = System.Diagnostics.Stopwatch.StartNew();
        var recording = !waitForSpeech;
        var speechHeard = !waitForSpeech;
        var silence = System.Diagnostics.Stopwatch.StartNew();

        using (var writer = new WaveFileWriter(destination, RecognitionFormat))
        {
            try
            {
                await foreach (var buffer in recorder.CaptureAsync(cancellationToken))
                {
                    var raw = buffer.Data.Span;
                    var samples = new byte[raw.Length];
                    raw.CopyTo(samples);
                    ApplyPreprocessor(samples);
                    var level = AudioLevel.FromPcm16(samples);

                    if (onLevel is not null && levelClock.ElapsedMilliseconds >= 33)
                    {
                        onLevel(level);
                        levelClock.Restart();
                    }

                    if (!recording)
                    {
                        if (level < SpeechThreshold)
                            continue;

                        recording = true;
                        speechHeard = true;
                        silence.Restart();
                    }

                    writer.Write(samples);

                    if (!endOnSilence)
                        continue;

                    if (level >= SilenceThreshold)
                    {
                        silence.Restart();
                        continue;
                    }

                    if (speechHeard &&
                        destination.Length >= MinimumSpeechBytes &&
                        silence.Elapsed >= endSilence)
                    {
                        break;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        destination.Position = 0;
        return destination;
    }

    private void ApplyPreprocessor(Span<byte> pcmBytes)
    {
        if (_preprocessor is null || pcmBytes.Length < 2)
            return;

        var samples = MemoryMarshal.Cast<byte, short>(pcmBytes);
        _preprocessor.Process(samples, RecognitionFormat.SampleRate);
    }
}

