namespace Tars;

internal interface IInteractionChannel
{
    Task RunAsync(CancellationToken cancellationToken = default);
}
