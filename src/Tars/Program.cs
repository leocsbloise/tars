using System.ClientModel;
using Tars;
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

var chatOptions = new ChatOptions
{
    Tools =
    [
        AIFunctionFactory.Create(DeviceLocation.GetCurrentAsync, name: "get_current_location"),
        AIFunctionFactory.Create(ReverseGeocoding.ResolveAsync, name: "resolve_place_from_coordinates"),
        AIFunctionFactory.Create(Weather.GetCurrentAsync, name: "get_current_weather")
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
var microphone = new WindowsMicrophone();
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
