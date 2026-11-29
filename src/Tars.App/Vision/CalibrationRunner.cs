namespace Tars.App.Vision;

internal sealed class CalibrationRunner
{
    private readonly List<HandFeatures> _samples = [];
    private CalibrationStep _step = CalibrationStep.ChooseCamera;
    private HandPrototype? _openPalm;
    private HandPrototype? _closedFist;
    private GestureClassifier? _verifier;
    private int _verifyHold;
    private string _status = "";

    public CalibrationStep Step => _step;

    public int RequiredSamples { get; } = 20;

    public int RequiredVerifyFrames { get; } = 14;

    public float Progress
    {
        get
        {
            if (_step is CalibrationStep.VerifyListen or CalibrationStep.VerifyStop or CalibrationStep.VerifyCancel)
                return Math.Clamp(_verifyHold / (float)RequiredVerifyFrames, 0f, 1f);

            return Math.Clamp(_samples.Count / (float)RequiredSamples, 0f, 1f);
        }
    }

    public string Prompt => _step switch
    {
        CalibrationStep.ChooseCamera => "ESCOLHA A CAMERA",
        CalibrationStep.Framing => "COLOQUE A MAO NO CENTRO",
        CalibrationStep.OpenPalm => "ABRA A PALMA E SEGURE",
        CalibrationStep.ClosedFist => "FECHE O PUNHO E SEGURE",
        CalibrationStep.VerifyListen => "GESTO: OUVIR — PALMA ABERTA",
        CalibrationStep.VerifyStop => "GESTO: PARAR — ABAIXE A MAO",
        CalibrationStep.VerifyCancel => "GESTO: INTERROMPER — PUNHO",
        CalibrationStep.Done => "CALIBRACAO CONCLUIDA",
        _ => "CALIBRANDO"
    };

    public string Detail => _step switch
    {
        CalibrationStep.Framing => _status.Length > 0 ? _status : "Aguarde o contorno verde na sua mao",
        CalibrationStep.OpenPalm => "Este gesto inicia a escuta",
        CalibrationStep.ClosedFist => "Este gesto interrompe a resposta",
        CalibrationStep.VerifyListen => "Prove o gesto de ouvir",
        CalibrationStep.VerifyStop => "Prove o gesto de parar",
        CalibrationStep.VerifyCancel => "Prove o gesto de interromper",
        CalibrationStep.Done => "Gestos confirmados",
        _ => ""
    };

    public string Status => _status;

    public bool HandLocked => _status is "MAO DETECTADA" or "GESTO CONFIRMADO" or "OK: OUVIR" or "OK: PARAR" or "OK: INTERROMPER";

    public void Begin(bool hasCamera)
    {
        _samples.Clear();
        _openPalm = null;
        _closedFist = null;
        _verifier = null;
        _verifyHold = 0;
        _status = "";
        _step = hasCamera ? CalibrationStep.Framing : CalibrationStep.ChooseCamera;
    }

    public void SetCameraChosen()
    {
        if (_step == CalibrationStep.ChooseCamera)
            _step = CalibrationStep.Framing;
    }

    public bool Observe(HandFeatures features)
    {
        switch (_step)
        {
            case CalibrationStep.Framing:
                if (!features.Present || features.Area < 0.04f)
                {
                    _samples.Clear();
                    _status = "PROCURANDO MAO…";
                    return false;
                }

                var centered = Math.Abs(features.CenterX - 0.5f) < 0.24f
                    && features.CenterY is >= 0.2f and <= 0.88f;
                if (!centered)
                {
                    _samples.Clear();
                    _status = "CENTRALIZE A MAO";
                    return false;
                }

                _status = "MAO DETECTADA";
                _samples.Add(features);
                if (_samples.Count >= RequiredSamples)
                {
                    _samples.Clear();
                    _step = CalibrationStep.OpenPalm;
                    _status = "AGORA: PALMA ABERTA";
                }

                return true;

            case CalibrationStep.OpenPalm:
                return CapturePrototype(features, wantPalm: true, () =>
                {
                    _openPalm = HandPrototype.FromSamples(_samples);
                    _samples.Clear();
                    _step = CalibrationStep.ClosedFist;
                    _status = "AGORA: PUNHO FECHADO";
                });

            case CalibrationStep.ClosedFist:
                return CapturePrototype(features, wantPalm: false, () =>
                {
                    _closedFist = HandPrototype.FromSamples(_samples);
                    _samples.Clear();
                    BeginVerification();
                });

            case CalibrationStep.VerifyListen:
                return Verify(features, RecognizedGesture.OpenPalm, "OK: OUVIR", CalibrationStep.VerifyStop);

            case CalibrationStep.VerifyStop:
                return Verify(features, RecognizedGesture.HandLost, "OK: PARAR", CalibrationStep.VerifyCancel);

            case CalibrationStep.VerifyCancel:
                return Verify(features, RecognizedGesture.ClosedFist, "OK: INTERROMPER", CalibrationStep.Done);

            default:
                return false;
        }
    }

    public GestureCalibration? TryFinish(GestureCalibration current, string? cameraId, bool mirror)
    {
        if (_step != CalibrationStep.Done || _openPalm is null || _closedFist is null)
            return null;

        return new GestureCalibration
        {
            CameraId = cameraId,
            MirrorPreview = mirror,
            ConfidenceThreshold = current.ConfidenceThreshold,
            HoldMilliseconds = current.HoldMilliseconds,
            CooldownMilliseconds = current.CooldownMilliseconds,
            IsComplete = true,
            OpenPalm = _openPalm,
            ClosedFist = _closedFist
        };
    }

    private bool CapturePrototype(HandFeatures features, bool wantPalm, Action onComplete)
    {
        if (!features.Present)
        {
            _samples.Clear();
            _status = "MOSTRE A MAO";
            return false;
        }

        var looksRight = wantPalm
            ? features.Hint == RecognizedGesture.OpenPalm || features.ExtendedFingers >= 3
            : features.Hint == RecognizedGesture.ClosedFist || features.ExtendedFingers <= 1;

        if (!looksRight)
        {
            _samples.Clear();
            _status = wantPalm
                ? $"ABRA A PALMA ({features.ExtendedFingers} DEDOS)"
                : $"FECHE O PUNHO ({features.ExtendedFingers} DEDOS)";
            return false;
        }

        _status = "MAO DETECTADA";
        _samples.Add(features);
        if (_samples.Count >= RequiredSamples)
            onComplete();

        return true;
    }

    private void BeginVerification()
    {
        var draft = new GestureCalibration
        {
            IsComplete = true,
            OpenPalm = _openPalm,
            ClosedFist = _closedFist,
            ConfidenceThreshold = 0.35f
        };
        _verifier = new GestureClassifier(draft);
        _verifyHold = 0;
        _step = CalibrationStep.VerifyListen;
        _status = "PROVE: OUVIR";
    }

    private bool Verify(HandFeatures features, RecognizedGesture expected, string okLabel, CalibrationStep next)
    {
        if (_verifier is null)
            return false;

        RecognizedGesture gesture;
        float confidence;
        if (expected == RecognizedGesture.HandLost)
        {
            gesture = features.Present ? RecognizedGesture.None : RecognizedGesture.HandLost;
            confidence = features.Present ? 0f : 1f;
        }
        else
        {
            (gesture, confidence, _) = _verifier.Classify(features);
        }

        var match = gesture == expected && (expected == RecognizedGesture.HandLost || confidence >= 0.35f);
        if (!match)
        {
            _verifyHold = Math.Max(0, _verifyHold - 2);
            _status = expected switch
            {
                RecognizedGesture.OpenPalm => features.Present ? "ABRA A PALMA" : "MOSTRE A MAO",
                RecognizedGesture.ClosedFist => features.Present ? "FECHE O PUNHO" : "MOSTRE A MAO",
                RecognizedGesture.HandLost => "ABAIXE A MAO / SAIA DO QUADRO",
                _ => "AJUSTE O GESTO"
            };
            return false;
        }

        _verifyHold++;
        _status = "GESTO CONFIRMADO";
        if (_verifyHold < RequiredVerifyFrames)
            return true;

        _status = okLabel;
        _verifyHold = 0;
        _step = next;
        if (next == CalibrationStep.Done)
            _status = "CALIBRACAO CONCLUIDA";
        else if (next == CalibrationStep.VerifyStop)
            _status = "PROVE: PARAR";
        else if (next == CalibrationStep.VerifyCancel)
            _status = "PROVE: INTERROMPER";

        return true;
    }
}
