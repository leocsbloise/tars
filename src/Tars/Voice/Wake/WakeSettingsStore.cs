using System.Text.Json;
using System.Text.Json.Nodes;

namespace Tars.Voice.Wake;

internal static class WakeSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static WakeEngineKind Load(string configPath)
    {
        try
        {
            if (!File.Exists(configPath))
                return WakeEngineKind.Onnx;

            using var document = JsonDocument.Parse(File.ReadAllText(configPath));
            if (document.RootElement.TryGetProperty("Wake", out var wake) &&
                wake.TryGetProperty("Engine", out var engine))
            {
                return WakeEngineKindParser.Parse(engine.GetString());
            }
        }
        catch
        {
            // default
        }

        return WakeEngineKind.Onnx;
    }

    public static void Save(string configPath, WakeEngineKind kind)
    {
        try
        {
            JsonNode root = File.Exists(configPath)
                ? JsonNode.Parse(File.ReadAllText(configPath)) ?? new JsonObject()
                : new JsonObject();

            var wake = root["Wake"] as JsonObject ?? new JsonObject();
            wake["Engine"] = WakeEngineKindParser.ToWire(kind);
            root["Wake"] = wake;
            File.WriteAllText(configPath, root.ToJsonString(JsonOptions));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Wake settings: falha ao salvar ({ex.Message})");
        }
    }
}
