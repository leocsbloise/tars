using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace Tars;

/// <summary>
/// Gera WAVs de onboarding via ElevenLabs uma vez por voz e grava em Assets/OnboardingTts/{voiceId}/.
/// Uso: Tars --generate-onboarding-tts [--force]
/// </summary>
internal static class OnboardingTtsGenerator
{
    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        var force = args.Contains("--force", StringComparer.OrdinalIgnoreCase);
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.Local.json", optional: false)
            .Build();

        var apiKey = configuration["ElevenLabs:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            Console.Error.WriteLine("ElevenLabs:ApiKey ausente em appsettings.Local.json.");
            return 1;
        }

        var model = configuration["ElevenLabs:Model"] ?? "eleven_flash_v2_5";
        var language = configuration["ElevenLabs:LanguageCode"] ?? "pt";
        var configuredVoice = configuration["ElevenLabs:VoiceId"]?.Trim();

        var projectAssets = ResolveProjectAssetsDirectory();
        var voiceIds = LoadVoiceIds(projectAssets, configuredVoice);

        Console.WriteLine($"Onboarding TTS: {OnboardingLine.All.Count} linhas × {voiceIds.Count} voz(es) → {projectAssets}");
        Console.WriteLine($"Modelo={model} language={language} force={force}");

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.Add("xi-api-key", apiKey);

        var failures = 0;
        foreach (var voiceId in voiceIds)
        {
            var outDir = Path.Combine(projectAssets, voiceId);
            Directory.CreateDirectory(outDir);
            Console.WriteLine($"Voz {voiceId}:");

            foreach (var line in OnboardingLine.All)
            {
                var path = Path.Combine(outDir, $"{line.Id}.wav");
                if (!force && File.Exists(path) && new FileInfo(path).Length > 44)
                {
                    Console.WriteLine($"  skip  {line.Id}");
                    continue;
                }

                try
                {
                    Console.WriteLine($"  gen   {line.Id} …");
                    var wav = await SynthesizeWavAsync(http, voiceId, model, language, line.Text, cancellationToken);
                    await File.WriteAllBytesAsync(path, wav, cancellationToken);
                    Console.WriteLine($"  ok    {line.Id} ({wav.Length} bytes)");
                    await Task.Delay(250, cancellationToken);
                }
                catch (Exception ex)
                {
                    failures++;
                    Console.Error.WriteLine($"  FAIL  {line.Id}: {ex.Message}");
                }
            }
        }

        WriteVoicesManifest(projectAssets, voiceIds);

        if (failures > 0)
        {
            Console.Error.WriteLine($"Concluído com {failures} falha(s).");
            return 2;
        }

        Console.WriteLine("Concluído.");
        return 0;
    }

    private static async Task<byte[]> SynthesizeWavAsync(
        HttpClient http,
        string voiceId,
        string modelId,
        string languageCode,
        string text,
        CancellationToken cancellationToken)
    {
        // Delega ao synthesizer temporário da voz alvo para manter formato idêntico ao runtime.
        var tts = await ElevenSpeechSynthesizer.CreateAsync(http, voiceId, modelId, languageCode, cancellationToken);
        var response = await tts.GetAudioAsync(text, cancellationToken: cancellationToken);
        var content = response.Contents.OfType<Microsoft.Extensions.AI.DataContent>().FirstOrDefault();
        if (content?.Data is not { Length: > 0 } data)
            throw new InvalidOperationException("ElevenLabs retornou áudio vazio.");
        return data.ToArray();
    }

    private static List<string> LoadVoiceIds(string assetsRoot, string? configuredVoice)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(configuredVoice))
            ids.Add(configuredVoice.Trim());

        // Fallback histórico do synthesizer.
        ids.Add("pNInz6obpgDQGcFmaJgB");

        var manifest = Path.Combine(assetsRoot, "voices.json");
        if (File.Exists(manifest))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
                if (doc.RootElement.TryGetProperty("voiceIds", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        var id = item.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(id))
                            ids.Add(id);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Aviso: nao li voices.json ({ex.Message}).");
            }
        }

        return ids.OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    private static void WriteVoicesManifest(string assetsRoot, IReadOnlyList<string> voiceIds)
    {
        var path = Path.Combine(assetsRoot, "voices.json");
        var json = JsonSerializer.Serialize(
            new { voiceIds },
            new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
    }

    private static string ResolveProjectAssetsDirectory()
    {
        // Preferência: pasta do projeto fonte (para versionar no git), senão BaseDirectory.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "Assets", "OnboardingTts");
            var csproj = Path.Combine(dir.FullName, "Tars.csproj");
            if (File.Exists(csproj))
            {
                Directory.CreateDirectory(candidate);
                return candidate;
            }

            dir = dir.Parent;
        }

        var fallback = Path.Combine(AppContext.BaseDirectory, "Assets", "OnboardingTts");
        Directory.CreateDirectory(fallback);
        return fallback;
    }
}
