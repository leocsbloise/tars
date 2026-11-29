namespace Jarvis;

internal sealed class ConsoleChannel : IInteractionChannel
{
    private const int TypingDelayMilliseconds = 18;

    private readonly JarvisSession _session;

    public ConsoleChannel(JarvisSession session)
    {
        _session = session;
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        Console.WriteLine("Conversa iniciada. Uma linha vazia encerra.");

        while (!cancellationToken.IsCancellationRequested)
        {
            Console.Write("Voce: ");
            var input = Console.ReadLine();
            if (string.IsNullOrWhiteSpace(input))
                break;

            Console.Write("Jarvis: ");

            await foreach (var chunk in _session.SendAsync(input, cancellationToken))
            {
                foreach (var character in chunk)
                {
                    Console.Write(character);
                    await Task.Delay(TypingDelayMilliseconds, cancellationToken);
                }
            }

            Console.WriteLine();
            Console.WriteLine();
        }
    }
}
