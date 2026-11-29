namespace Tars.App.Vision;

internal enum RecognizedGesture
{
    None,
    OpenPalm,
    ClosedFist,
    HandLost
}

internal enum GestureAction
{
    None,
    ListenStart,
    ListenStop,
    Cancel
}

internal enum CalibrationStep
{
    ChooseCamera,
    Framing,
    OpenPalm,
    ClosedFist,
    VerifyListen,
    VerifyStop,
    VerifyCancel,
    Done
}
