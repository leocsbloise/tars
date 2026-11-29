using System.IO.Pipes;
using Jarvis.Protocol;

namespace Jarvis.App;

internal sealed class JarvisPipeClient
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private Stream? _stream;

    public event Action<WireMessage>? MessageReceived;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeClientStream(".", JarvisPipe.Name, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(1500, cancellationToken);
                _stream = pipe;

                while (pipe.IsConnected && !cancellationToken.IsCancellationRequested)
                {
                    var message = await JarvisPipe.ReadAsync(pipe, cancellationToken);
                    if (message is null)
                        break;

                    MessageReceived?.Invoke(message);
                }
            }
            catch (TimeoutException)
            {
            }
            catch (IOException)
            {
                await Task.Delay(400, cancellationToken);
            }
            finally
            {
                _stream = null;
            }
        }
    }

    public async Task<bool> SendAsync(WireMessage message)
    {
        var stream = _stream;
        if (stream is null)
            return false;

        await _writeLock.WaitAsync();
        try
        {
            if (!stream.CanWrite)
                return false;

            await JarvisPipe.WriteAsync(stream, message);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        finally
        {
            _writeLock.Release();
        }
    }
}
