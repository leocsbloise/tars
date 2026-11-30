using System.Collections.Concurrent;
using Tars.Protocol;

namespace Tars.Browser;

/// <summary>Host → app browser commands com resposta correlacionada no pipe.</summary>
internal sealed class BrowserPipeBridge
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<WireMessage>> _pending = new();
    private Func<WireMessage, CancellationToken, Task>? _send;
    private int _bound;

    public void Bind(Func<WireMessage, CancellationToken, Task> send)
    {
        _send = send;
        Interlocked.Exchange(ref _bound, 1);
    }

    public void Unbind()
    {
        Interlocked.Exchange(ref _bound, 0);
        _send = null;
        foreach (var key in _pending.Keys)
        {
            if (_pending.TryRemove(key, out var tcs))
                tcs.TrySetException(new InvalidOperationException("App desconectou durante comando de browser."));
        }
    }

    public void HandleResult(WireMessage message)
    {
        if (string.IsNullOrWhiteSpace(message.RequestId))
            return;

        if (_pending.TryRemove(message.RequestId, out var tcs))
            tcs.TrySetResult(message);
    }

    public async Task<string> ExecuteAsync(
        string action,
        string? text = null,
        string? message = null,
        float? width = null,
        float? height = null,
        float? value = null,
        CancellationToken cancellationToken = default)
    {
        // Tools do LLM ligam o browser sob demanda.
        if (!BrowserSettingsStore.Load().Enabled
            && !string.Equals(action, WireBrowserAction.Hide, StringComparison.OrdinalIgnoreCase))
        {
            BrowserSettingsStore.Save(new BrowserSettings { Enabled = true });
        }

        if (Volatile.Read(ref _bound) == 0 || _send is null)
            return "Browser indisponivel: o app Tars nao esta conectado ao host.";

        var requestId = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<WireMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(requestId, tcs))
            return "Falha interna ao enfileirar comando de browser.";

        using var reg = cancellationToken.Register(() =>
        {
            if (_pending.TryRemove(requestId, out var pending))
                pending.TrySetCanceled(cancellationToken);
        });

        try
        {
            await _send(new WireMessage
            {
                Type = WireMessageType.BrowserCommand,
                RequestId = requestId,
                Action = action,
                Text = text,
                Message = message,
                Width = width,
                Height = height,
                Value = value
            }, cancellationToken);

            var completed = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(45), cancellationToken));
            if (completed != tcs.Task)
            {
                _pending.TryRemove(requestId, out _);
                return "Timeout aguardando o app executar o comando de browser.";
            }

            var result = await tcs.Task;
            if (result.Ok == false)
                return string.IsNullOrWhiteSpace(result.Message) ? "Comando de browser falhou." : result.Message!;

            return result.Message
                ?? result.Text
                ?? "ok";
        }
        catch (OperationCanceledException)
        {
            _pending.TryRemove(requestId, out _);
            throw;
        }
        catch (Exception ex)
        {
            _pending.TryRemove(requestId, out _);
            return $"Browser erro: {ex.Message}";
        }
    }
}
