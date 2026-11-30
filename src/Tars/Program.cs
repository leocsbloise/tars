using System.ClientModel;
using Tars;
using Tars.Browser;
using Tars.Mesh;
using Tars.Protocol;
using Tars.Voice.Dsp;
using Tars.Voice.Wake;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using OpenAI;

var configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.Local.json", optional: false)
    .Build();

var configPath = Path.Combine(AppContext.BaseDirectory, "appsettings.Local.json");
Console.OutputEncoding = System.Text.Encoding.UTF8;

if (args.Contains("--generate-onboarding-tts"))
    return await OnboardingTtsGenerator.RunAsync(args);

var apiKey = configuration["Grok:ApiKey"];
var endpoint = configuration["Grok:Endpoint"];
var model = configuration["Grok:Model"];

if (string.IsNullOrWhiteSpace(apiKey) ||
    string.IsNullOrWhiteSpace(endpoint) ||
    string.IsNullOrWhiteSpace(model))
{
    Console.Error.WriteLine("A configuracao do Grok em appsettings.Local.json esta incompleta.");
    return 1;
}

using IChatClient chatClient = new OpenAI.Chat.ChatClient(
        model,
        new ApiKeyCredential(apiKey),
        new OpenAIClientOptions { Endpoint = new Uri(endpoint) })
    .AsIChatClient()
    .AsBuilder()
    .UseFunctionInvocation(configure: client => client.IncludeDetailedErrors = true)
    .Build();

var browserBridge = new BrowserPipeBridge();
BrowserTools.Attach(browserBridge);
var meshBridge = new MeshPipeBridge();
MeshTools.Attach(meshBridge);

var chatOptions = new ChatOptions
{
    Tools =
    [
        AIFunctionFactory.Create(DeviceLocation.GetCurrentAsync, name: "get_current_location"),
        AIFunctionFactory.Create(ReverseGeocoding.ResolveAsync, name: "resolve_place_from_coordinates"),
        AIFunctionFactory.Create(Weather.GetCurrentAsync, name: "get_current_weather"),
        AIFunctionFactory.Create(BrowserTools.ShowAsync, name: "browser_show"),
        AIFunctionFactory.Create(BrowserTools.HideAsync, name: "browser_hide"),
        AIFunctionFactory.Create(BrowserTools.GotoAsync, name: "browser_goto"),
        AIFunctionFactory.Create(BrowserTools.SnapshotAsync, name: "browser_snapshot"),
        AIFunctionFactory.Create(BrowserTools.ClickAsync, name: "browser_click"),
        AIFunctionFactory.Create(BrowserTools.FillAsync, name: "browser_fill"),
        AIFunctionFactory.Create(BrowserTools.GetTextAsync, name: "browser_get_text"),
        AIFunctionFactory.Create(BrowserTools.ResizeAsync, name: "browser_resize"),
        AIFunctionFactory.Create(BrowserTools.ScrollAsync, name: "browser_scroll"),
        AIFunctionFactory.Create(BrowserTools.PressKeyAsync, name: "browser_press_key"),
        AIFunctionFactory.Create(MeshTools.ListEntitiesAsync, name: "mesh_list_entities"),
        AIFunctionFactory.Create(MeshTools.CenterEntityAsync, name: "mesh_center_entity")
    ]
};

var promptsPath = Path.Combine(AppContext.BaseDirectory, "system-prompts.txt");
if (!File.Exists(promptsPath))
{
    Console.Error.WriteLine($"Arquivo de system prompts nao encontrado: {promptsPath}");
    return 1;
}

var systemMessages = File.ReadAllText(promptsPath)
    .Split("-----", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
    .Select(prompt => new ChatMessage(ChatRole.System, prompt));

var elevenKey = configuration["ElevenLabs:ApiKey"];
if (string.IsNullOrWhiteSpace(elevenKey))
{
    Console.Error.WriteLine("A configuracao do ElevenLabs em appsettings.Local.json esta incompleta.");
    return 1;
}

using var elevenLabs = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
elevenLabs.DefaultRequestHeaders.Add("xi-api-key", elevenKey);

var session = new TarsSession(chatClient, chatOptions, systemMessages);
var micGateCalibration = MicGateCalibrationStore.Load();
using var audioPreprocessor = AudioPreprocessorFactory.Create(configuration, micGateCalibration);
var microphone = new WindowsMicrophone(audioPreprocessor);
ISpeechToTextClient speechToText = new ElevenSpeechToText(elevenLabs);
var textToSpeech = await ElevenSpeechSynthesizer.CreateAsync(
    elevenLabs,
    configuration["ElevenLabs:VoiceId"],
    configuration["ElevenLabs:Model"],
    configuration["ElevenLabs:LanguageCode"] ?? "pt");
var speaker = new WindowsSpeaker();

IAudioEncoder wakeEncoder = new MfccAudioEncoder();
var wakeTemplates = new WakeTemplateStore();
var wakeEnrollment = new WakeEnrollmentService(wakeEncoder, wakeTemplates);
var wakeFactory = new WakeWordDetectorFactory(wakeEncoder, wakeTemplates);
var userProfiles = new UserProfileStore();
session.UpsertProfileBlock(userProfiles.RenderSystemBlock());

var configuredEngine = WakeEngineKindParser.Parse(configuration["Wake:Engine"]);
// Sem matrícula, não inicia em enrolled (evita idle infinito sem templates).
var wakeEngine = configuredEngine == WakeEngineKind.Enrolled && !wakeTemplates.HasEnrollment
    ? WakeEngineKind.Onnx
    : configuredEngine;

if (args.Contains("--host"))
{
    if (args.Contains("--smoke-browser"))
    {
        BrowserSettingsStore.Save(new BrowserSettings { Enabled = true });
        Console.WriteLine("SMOKE browser: BROWSER ligado. Aguarde o app conectar e o goto em example.com.");
        _ = Task.Run(async () =>
        {
            for (var attempt = 0; attempt < 90; attempt++)
            {
                await Task.Delay(1000);
                var gotoResult = await browserBridge.ExecuteAsync(
                    WireBrowserAction.Goto,
                    text: "https://example.com");
                if (gotoResult.Contains("indisponivel", StringComparison.OrdinalIgnoreCase)
                    || gotoResult.Contains("desligado", StringComparison.OrdinalIgnoreCase)
                    || gotoResult.Contains("desconect", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                Console.WriteLine($"SMOKE browser_goto: {gotoResult}");
                var snapshot = await browserBridge.ExecuteAsync(WireBrowserAction.Snapshot);
                var preview = snapshot.Length > 240 ? snapshot[..240] + "..." : snapshot;
                Console.WriteLine($"SMOKE browser_snapshot: {preview}");
                var ok = gotoResult.Contains("Navegou", StringComparison.OrdinalIgnoreCase)
                    || snapshot.Contains("example", StringComparison.OrdinalIgnoreCase);
                Console.WriteLine(ok ? "SMOKE browser: OK" : "SMOKE browser: FAIL");
                Environment.Exit(ok ? 0 : 1);
                return;
            }

            Console.WriteLine("SMOKE browser: FAIL timeout aguardando app/WebView2");
            Environment.Exit(2);
        });
    }

    var bargeOptions = BargeInOptions.FromConfiguration(configuration);
    var host = new TarsHost(
        session,
        microphone,
        speechToText,
        textToSpeech,
        speaker,
        wakeFactory,
        wakeEnrollment,
        wakeTemplates,
        userProfiles,
        browserBridge,
        meshBridge,
        audioPreprocessor,
        bargeOptions,
        wakeEngine,
        configPath);
    await host.RunAsync();
    return 0;
}

IInteractionChannel channel = args.Contains("--voice")
    ? new VoiceChannel(session, microphone, speechToText, textToSpeech, speaker)
    : new ConsoleChannel(session);

await channel.RunAsync();
return 0;
