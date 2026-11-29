using NAudio.Wave;

namespace Jarvis;

internal sealed class WindowsSpeaker : IAudioPlayback
{
    public async Task PlayAsync(Stream audio, CancellationToken cancellationToken = default, Action<float>? onLevel = null)
    {
        var envelope = onLevel is null ? null : AudioLevel.Envelope(audio, 30);
        audio.Position = 0;
        using var reader = new WaveFileReader(audio);
        using var output = new WaveOut();
        output.Init(reader);
        output.Play();

        var started = System.Diagnostics.Stopwatch.StartNew();
        var reported = -1;

        try
        {
            while (output.PlaybackState == PlaybackState.Playing && !cancellationToken.IsCancellationRequested)
            {
                if (envelope is { Length: > 0 } && onLevel is not null)
                {
                    var index = (int)(started.Elapsed.TotalSeconds * 30);
                    if (index != reported && index < envelope.Length)
                    {
                        reported = index;
                        onLevel(envelope[index]);
                    }
                }

                await Task.Delay(33, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            output.Stop();
        }
    }
}
