namespace Tars;

internal sealed class VoiceConversationLoop
{
    public static readonly TimeSpan FollowUpWindow = TimeSpan.FromSeconds(8);

    private readonly IAudioCapture _microphone;
    private DateTime _armedUntilUtc = DateTime.MinValue;

    public VoiceConversationLoop(IAudioCapture microphone)
    {
        _microphone = microphone;
    }

    public bool IsArmed => DateTime.UtcNow < _armedUntilUtc;

    public TimeSpan RemainingArmed =>
        IsArmed ? _armedUntilUtc - DateTime.UtcNow : TimeSpan.Zero;

    public void Arm() => _armedUntilUtc = DateTime.UtcNow + FollowUpWindow;

    public void Disarm() => _armedUntilUtc = DateTime.MinValue;

    /// <summary>
    /// Waits for the next spoken utterance (VAD). While armed, abandons after the follow-up window.
    /// </summary>
    public async Task<Stream?> WaitForUtteranceAsync(
        CancellationToken cancellationToken = default,
        Action<float>? onLevel = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (IsArmed)
        {
            var remaining = _armedUntilUtc - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                Disarm();
            }
            else
            {
                using var armed = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                armed.CancelAfter(remaining);

                try
                {
                    var followUp = await _microphone.CaptureUtteranceAsync(
                        armed.Token,
                        onLevel,
                        waitForSpeech: true);

                    if (followUp.Length >= 1000)
                    {
                        Disarm();
                        return followUp;
                    }

                    await followUp.DisposeAsync();
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Follow-up window elapsed without speech.
                }

                Disarm();
                return null;
            }
        }

        // Idle always-on: wait indefinitely for speech, then capture until silence.
        return await _microphone.CaptureUtteranceAsync(
            cancellationToken,
            onLevel,
            waitForSpeech: true);
    }
}
