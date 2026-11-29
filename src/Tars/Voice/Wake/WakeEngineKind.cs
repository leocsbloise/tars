namespace Tars.Voice.Wake;

internal enum WakeEngineKind
{
    Enrolled,
    Onnx,
    Whisper
}

internal static class WakeEngineKindParser
{
    public static WakeEngineKind Parse(string? value)
    {
        if (string.Equals(value, "whisper", StringComparison.OrdinalIgnoreCase))
            return WakeEngineKind.Whisper;
        if (string.Equals(value, "onnx", StringComparison.OrdinalIgnoreCase))
            return WakeEngineKind.Onnx;
        return WakeEngineKind.Enrolled;
    }

    public static string ToWire(WakeEngineKind kind) => kind switch
    {
        WakeEngineKind.Whisper => "whisper",
        WakeEngineKind.Onnx => "onnx",
        _ => "enrolled"
    };

    public static string DisplayName(WakeEngineKind kind) => kind switch
    {
        WakeEngineKind.Whisper => "Whisper (local)",
        WakeEngineKind.Onnx => "ONNX (local)",
        _ => "Matriculado (Ei Tars)"
    };
}
