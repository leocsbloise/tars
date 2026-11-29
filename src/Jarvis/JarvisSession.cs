using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Jarvis;

internal sealed class JarvisSession
{
    private readonly IChatClient _chat;
    private readonly ChatOptions _options;
    private readonly List<ChatMessage> _history;

    public JarvisSession(IChatClient chat, ChatOptions options, IEnumerable<ChatMessage> systemMessages)
    {
        _chat = chat;
        _options = options;
        _history = [.. systemMessages];
    }

    public async IAsyncEnumerable<string> SendAsync(
        string userText,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        _history.Add(new ChatMessage(ChatRole.User, userText));
        var updates = new List<ChatResponseUpdate>();

        await foreach (var update in _chat.GetStreamingResponseAsync(_history, _options, cancellationToken))
        {
            updates.Add(update);

            if (!string.IsNullOrEmpty(update.Text))
                yield return update.Text;
        }

        _history.AddMessages(updates);
    }
}
