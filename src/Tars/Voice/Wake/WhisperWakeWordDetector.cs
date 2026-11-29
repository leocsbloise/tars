using Whisper.net;
using Whisper.net.Ggml;

namespace Tars.Voice.Wake;

/// <summary>
/// Motor B: Whisper local (tiny) após VAD; match estrito de "Tars" em pt.
/// </summary>
internal sealed class WhisperWakeWordDetector : IWakeWordDetector
{
    private static readonly TimeSpan Cooldown = TimeSpan.FromMilliseconds(1500);

    private readonly string _modelPath;
    private WhisperFactory? _factory;
    private DateTime _cooldownUntil = DateTime.MinValue;
    private readonly SemaphoreSlim _init = new(1, 1);
    private bool _ready;

    public WhisperWakeWordDetector(string assetsDirectory)
    {
        Directory.CreateDirectory(assetsDirectory);
        _modelPath = Path.Combine(assetsDirectory, "ggml-tiny.bin");
    }

    public WakeEngineKind Kind => WakeEngineKind.Whisper;

    public async Task WaitForWakeAsync(IAudioFrameSource source, CancellationToken cancellationToken)
    {
        await EnsureReadyAsync(cancellationToken);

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

            // Exige enunciado mínimo e silêncio de fim; rejeita falas longas (anti-FP).
            var durationSec = pcm.Length / (float)(WakeAudio.SampleRate * 2);
            if (durationSec < 0.25f || silence.Elapsed < TimeSpan.FromMilliseconds(400))
                continue;

            recording = false;
            var snippet = pcm.ToArray();
            pcm.SetLength(0);

            if (durationSec > 1.6f)
            {
                Console.WriteLine($"Wake Whisper: enunciado longo ({durationSec:F2}s) ignorado.");
                continue;
            }

            var text = await TranscribeAsync(snippet, cancellationToken);
            Console.WriteLine($"Wake Whisper: \"{text}\"");
            if (!WakeAudio.LooksLikeTars(text))
                continue;

            _cooldownUntil = DateTime.UtcNow + Cooldown;
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private async Task EnsureReadyAsync(CancellationToken cancellationToken)
    {
        if (_ready)
            return;

        await _init.WaitAsync(cancellationToken);
        try
        {
            if (_ready)
                return;

            if (!File.Exists(_modelPath))
            {
                Console.WriteLine("Wake Whisper: baixando ggml-tiny.bin...");
                await using var model = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(
                    GgmlType.Tiny,
                    cancellationToken: cancellationToken);
                await using var file = File.Create(_modelPath);
                await model.CopyToAsync(file, cancellationToken);
            }

            _factory = WhisperFactory.FromPath(_modelPath);
            _ready = true;
            Console.WriteLine($"Wake Whisper: pronto ({_modelPath})");
        }
        finally
        {
            _init.Release();
        }
    }

    private async Task<string> TranscribeAsync(byte[] pcm, CancellationToken cancellationToken)
    {
        if (_factory is null)
            return "";

        await using var wav = WakeAudio.ToWav(pcm);
        using var processor = _factory.CreateBuilder()
            .WithLanguage("pt")
            .WithProbabilities()
            .Build();

        var parts = new List<string>();
        await foreach (var segment in processor.ProcessAsync(wav, cancellationToken))
        {
            // Preferir FN: exige probabilidade média alta quando disponível.
            if (segment.Probability is float p && p < 0.55f)
                continue;

            if (!string.IsNullOrWhiteSpace(segment.Text))
                parts.Add(segment.Text.Trim());
        }

        return string.Join(' ', parts);
    }

    public ValueTask DisposeAsync()
    {
        _factory?.Dispose();
        _factory = null;
        _init.Dispose();
        return ValueTask.CompletedTask;
    }
}
