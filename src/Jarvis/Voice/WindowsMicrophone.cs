using NAudio.Wave;

namespace Jarvis;

internal sealed class WindowsMicrophone : IAudioCapture
{
    private static readonly WaveFormat RecognitionFormat = new(16000, 16, 1);

    public async Task<Stream> CaptureUntilReleaseAsync(CancellationToken cancellationToken = default, Action<float>? onLevel = null)
    {
        using var recorder = new WasapiRecorderBuilder()
            .WithFormat(RecognitionFormat)
            .Build();

        var destination = new MemoryStream();
        var levelClock = System.Diagnostics.Stopwatch.StartNew();
        using (var writer = new WaveFileWriter(destination, RecognitionFormat))
        {
            try
            {
                await foreach (var buffer in recorder.CaptureAsync(cancellationToken))
                {
                    var samples = buffer.Data.Span;
                    writer.Write(samples);

                    if (onLevel is not null && levelClock.ElapsedMilliseconds >= 33)
                    {
                        onLevel(AudioLevel.FromPcm16(samples));
                        levelClock.Restart();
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
}
