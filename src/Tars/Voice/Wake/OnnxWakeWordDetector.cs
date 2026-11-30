using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Tars.Voice.Wake;

/// <summary>
/// Motor A: classificador local via ONNX (se <c>tars.onnx</c> existir) ou scorer
/// acústico conservador de envelope — limiar alto para preferir FN a FP.
/// </summary>
internal sealed class OnnxWakeWordDetector : IWakeWordDetector
{
    private const float HitThreshold = 0.88f;
    private static readonly TimeSpan Cooldown = TimeSpan.FromMilliseconds(1500);

    private readonly string _modelPath;
    private InferenceSession? _session;
    private DateTime _cooldownUntil = DateTime.MinValue;

    public OnnxWakeWordDetector(string assetsDirectory)
    {
        Directory.CreateDirectory(assetsDirectory);
        _modelPath = Path.Combine(assetsDirectory, "tars.onnx");
        if (File.Exists(_modelPath))
        {
            _session = new InferenceSession(_modelPath);
            Console.WriteLine($"Wake ONNX: carregado {_modelPath}");
        }
        else
        {
            Console.WriteLine("Wake ONNX: sem tars.onnx — usando scorer acustico conservador.");
        }
    }

    public WakeEngineKind Kind => WakeEngineKind.Onnx;

    public async Task WaitForWakeAsync(IAudioFrameSource source, CancellationToken cancellationToken)
    {
        var frame = new byte[WakeAudio.FrameBytes];
        var pcm = new MemoryStream();
        var recording = false;
        var silence = System.Diagnostics.Stopwatch.StartNew();

        while (!cancellationToken.IsCancellationRequested)
        {
            if (!await source.TryReadAsync(frame, cancellationToken))
                break;

            var level = AudioLevel.FromPcm16(frame);

            if (!recording)
            {
                if (level < WakeAudio.SpeechThreshold || DateTime.UtcNow < _cooldownUntil)
                    continue;

                recording = true;
                pcm.SetLength(0);
                silence.Restart();
            }

            pcm.Write(frame);

            if (level >= WakeAudio.SilenceThreshold)
            {
                silence.Restart();
                continue;
            }

            // Fim do enunciado curto.
            if (pcm.Length < 16000 * 2 * 0.2 || silence.Elapsed < TimeSpan.FromMilliseconds(350))
                continue;

            var bytes = pcm.ToArray();
            recording = false;
            pcm.SetLength(0);

            var score = ScoreUtterance(bytes);
            if (score < HitThreshold)
            {
                if (score > 0.4f)
                    Console.WriteLine($"Wake ONNX: score {score:F2} (abaixo do limiar {HitThreshold:F2})");
                continue;
            }

            Console.WriteLine($"Wake ONNX: hit score={score:F2}");
            _cooldownUntil = DateTime.UtcNow + Cooldown;
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private float ScoreUtterance(ReadOnlySpan<byte> pcm)
    {
        var trimmed = WakeAudio.TrimSilence(pcm);
        var features = WakeAudio.BuildEnvelopeFeatures(trimmed);
        if (_session is null)
            return WakeAudio.ScoreShortWakeEnvelope(features);

        try
        {
            var input = new DenseTensor<float>(features, [1, features.Length]);
            var name = _session.InputMetadata.Keys.First();
            using var results = _session.Run([NamedOnnxValue.CreateFromTensor(name, input)]);
            var value = results.First().AsEnumerable<float>().FirstOrDefault();
            return Math.Clamp(value, 0, 1);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Wake ONNX inferencia falhou ({ex.Message}); fallback acustico.");
            return WakeAudio.ScoreShortWakeEnvelope(features);
        }
    }

    public ValueTask DisposeAsync()
    {
        _session?.Dispose();
        _session = null;
        return ValueTask.CompletedTask;
    }
}
