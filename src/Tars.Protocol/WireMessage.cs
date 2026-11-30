namespace Tars.Protocol;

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
    public const string Devices = "Devices";
    public const string SetInputDevice = "SetInputDevice";
    public const string SetOutputDevice = "SetOutputDevice";
    public const string VoicePause = "VoicePause";
    public const string VoiceResume = "VoiceResume";
    public const string SetWakeEngine = "SetWakeEngine";
    public const string EnrollmentStart = "EnrollmentStart";
    public const string EnrollmentCancel = "EnrollmentCancel";
    public const string EnrollmentCommit = "EnrollmentCommit";
    public const string EnrollmentClear = "EnrollmentClear";
    public const string EnrollmentProgress = "EnrollmentProgress";
    public const string OnboardingPhase = "OnboardingPhase";
    public const string OnboardingVisualDone = "OnboardingVisualDone";
}

public static class WireOnboardingPhase
{
    public const string WelcomeVisual = "welcomeVisual";
    public const string WelcomeSpeak = "welcomeSpeak";
    public const string AskName = "askName";
    public const string ConfirmName = "confirmName";
    public const string AskDob = "askDob";
    public const string ConfirmDob = "confirmDob";
    public const string ConfirmLocation = "confirmLocation";
    public const string VoiceEnroll = "voiceEnroll";
    public const string Ready = "ready";
}

public static class WireState
{
    public const string Idle = "idle";
    public const string Armed = "armed";
    public const string Listening = "listening";
    public const string Thinking = "thinking";
    public const string Speaking = "speaking";
}

public sealed class AudioDeviceInfo
{
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";
}

public sealed class WireMessage
{
    public string Type { get; set; } = "";

    public string? State { get; set; }

    public float? Value { get; set; }

    public string? Text { get; set; }

    public string? Message { get; set; }

    public string? DeviceId { get; set; }

    public AudioDeviceInfo[]? InputDevices { get; set; }

    public AudioDeviceInfo[]? OutputDevices { get; set; }

    public string? SelectedInputId { get; set; }

    public string? SelectedOutputId { get; set; }

    /// <summary>Motor de wake: "enrolled" | "onnx" | "whisper".</summary>
    public string? WakeEngine { get; set; }

    public string[]? AvailableWakeEngines { get; set; }

    public bool? WakeEnrolled { get; set; }
}
