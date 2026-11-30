using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Tars;

internal sealed class TarsSession
{
    private const string ProfileMarker = "Perfil do usuário (preenchido no onboarding";

    private readonly IChatClient _chat;
    private readonly ChatOptions _options;
    private readonly List<ChatMessage> _history;
    private readonly object _gate = new();

    public TarsSession(IChatClient chat, ChatOptions options, IEnumerable<ChatMessage> systemMessages)
    {
        _chat = chat;
        _options = options;
        _history = [.. systemMessages];
    }

    public void UpsertProfileBlock(string? block)
    {
        lock (_gate)
        {
            _history.RemoveAll(message =>
                message.Role == ChatRole.System
                && message.Text is { } text
                && text.Contains(ProfileMarker, StringComparison.Ordinal));

            if (!string.IsNullOrWhiteSpace(block))
                _history.Insert(0, new ChatMessage(ChatRole.System, block.Trim()));
        }
    }

    public async IAsyncEnumerable<string> SendAsync(
        string userText,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        List<ChatMessage> snapshot;
        lock (_gate)
        {
            _history.Add(new ChatMessage(ChatRole.User, userText));
            snapshot = [.. _history];
        }

        var updates = new List<ChatResponseUpdate>();

        await foreach (var update in _chat.GetStreamingResponseAsync(snapshot, _options, cancellationToken))
        {
            updates.Add(update);

            if (!string.IsNullOrEmpty(update.Text))
                yield return update.Text;
        }

        lock (_gate)
            _history.AddMessages(updates);
    }
}
