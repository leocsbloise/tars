using System.ClientModel;
using Jarvis;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using OpenAI;

const int TypingDelayMilliseconds = 18;

var configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.Local.json", optional: false)
    .Build();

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
        AIFunctionFactory.Create(Weather.GetCurrentAsync, name: "get_current_weather")
    ]
};

var promptsPath = Path.Combine(AppContext.BaseDirectory, "system-prompts.txt");
if (!File.Exists(promptsPath))
{
    Console.Error.WriteLine($"Arquivo de system prompts nao encontrado: {promptsPath}");
    return 1;
}

var history = new List<ChatMessage>();
foreach (var prompt in File.ReadAllText(promptsPath)
    .Split("-----", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
{
    history.Add(new ChatMessage(ChatRole.System, prompt));
}

Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine("Conversa iniciada. Uma linha vazia encerra.");

while (true)
{
    Console.Write("Voce: ");
    var input = Console.ReadLine();
    if (string.IsNullOrWhiteSpace(input))
        break;

    history.Add(new ChatMessage(ChatRole.User, input));

    Console.Write("Jarvis: ");
    var updates = new List<ChatResponseUpdate>();

    await foreach (var update in chatClient.GetStreamingResponseAsync(history, chatOptions))
    {
        updates.Add(update);

        if (string.IsNullOrEmpty(update.Text))
            continue;

        foreach (var character in update.Text)
        {
            Console.Write(character);
            await Task.Delay(TypingDelayMilliseconds);
        }
    }

    history.AddMessages(updates);

    Console.WriteLine();
    Console.WriteLine();
}

return 0;
