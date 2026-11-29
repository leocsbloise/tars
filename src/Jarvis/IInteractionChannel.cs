namespace Jarvis;

internal interface IInteractionChannel
{
    Task RunAsync(CancellationToken cancellationToken = default);
}
