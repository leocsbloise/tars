namespace Jarvis.Protocol;

public static class WireMessageType
{
    public const string ListenStart = "ListenStart";
    public const string ListenStop = "ListenStop";
    public const string Cancel = "Cancel";
    public const string State = "State";
    public const string Level = "Level";
    public const string Transcript = "Transcript";
    public const string TextDelta = "TextDelta";
    public const string Done = "Done";
    public const string Error = "Error";
}

public static class WireState
{
    public const string Idle = "idle";
    public const string Listening = "listening";
    public const string Thinking = "thinking";
    public const string Speaking = "speaking";
}

public sealed class WireMessage
{
    public string Type { get; set; } = "";

    public string? State { get; set; }

    public float? Value { get; set; }

    public string? Text { get; set; }

    public string? Message { get; set; }
}
