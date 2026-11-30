using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Windows.UI;

namespace Tars.App;

internal enum ShellMode
{
    Idle,
    Armed,
    Listening,
    Thinking,
    Speaking
}

internal enum WelcomeIntroPhase
{
    None,
    FormingWord,
    HoldingWord,
    MorphToCore,
    Done
}

internal sealed class SpacetimeMesh
{
    private const double FormDurationSec = 2.2;
    private const double HoldDurationSec = 10.0;
    private const double MorphDurationSec = 3.6;
    private const float MorphGatherPortion = 0.30f;

    private MeshPoint[] _mesh = [];
    private CorePoint[] _core = [];
    private int _columns;
    private int _rows;
    private float _width;
    private float _height;
    private float _centerX;
    private float _centerY;
    private float _agentX;
    private float _agentY;
    private float _coreRadius;
    private float _audio;
    private float _hand;
    private float _hoverX;
    private float _hoverY;
    private float _hoverStrength;
    private float _panX;
    private float _panY;
    private float _targetPanX;
    private float _targetPanY;
    private float _spacing;
    private float _gridWidth;
    private float _gridHeight;

    private WelcomeIntroPhase _intro = WelcomeIntroPhase.None;
    private double _introStartedAt = -1;
    private double _phaseStartedAt;
    private bool _introCompletedRaised;
    private (float X, float Y)[] _wordTargets = [];
    private (float X, float Y)[] _morphFrom = [];
    private int[] _morphRank = [];
    private int _boundaryCount;

    public WelcomeIntroPhase IntroPhase => _intro;

    public event Action? WelcomeIntroCompleted;

    /// <summary>Disparado ao entrar em FormingWord / HoldingWord / MorphToCore / Done.</summary>
    public event Action<WelcomeIntroPhase>? WelcomeIntroPhaseChanged;

    public void SetPanTarget(float panX, float panY)
    {
        _targetPanX = panX;
        _targetPanY = panY;
    }

    public void StartWelcomeIntro()
    {
        _intro = WelcomeIntroPhase.FormingWord;
        _introStartedAt = -1;
        _phaseStartedAt = 0;
        _introCompletedRaised = false;
        _wordTargets = [];
        _morphFrom = [];
        _morphRank = [];
        WelcomeIntroPhaseChanged?.Invoke(WelcomeIntroPhase.FormingWord);
    }

    public void SkipWelcomeIntro()
    {
        _intro = WelcomeIntroPhase.Done;
        _introCompletedRaised = true;
        _morphFrom = [];
        _morphRank = [];
    }

    public void Draw(
        CanvasDrawingSession session,
        float width,
        float height,
        double time,
        ShellMode mode,
        float targetAudio,
        float handPresence = 0f,
        float handNormX = 0.5f,
        float handNormY = 0.5f)
    {
        if (width < 2 || height < 2)
            return;

        Ensure(width, height);
        AdvanceIntro(time, width, height);

        _panX += (_targetPanX - _panX) * 0.22f;
        _panY += (_targetPanY - _panY) * 0.22f;

        var presence = _intro is WelcomeIntroPhase.FormingWord or WelcomeIntroPhase.HoldingWord or WelcomeIntroPhase.MorphToCore
            ? 0f
            : Math.Clamp(handPresence, 0f, 1f);
        _hand += (presence - _hand) * 0.22f;

        var targetX = Math.Clamp(handNormX, 0f, 1f) * _width;
        var targetY = Math.Clamp(handNormY, 0f, 1f) * _height;
        var follow = presence > 0.05f ? 0.28f : 0.12f;
        _hoverX += (targetX - _hoverX) * follow;
        _hoverY += (targetY - _hoverY) * follow;
        _hoverStrength += ((presence > 0.05f ? presence : 0f) - _hoverStrength) * 0.2f;

        var target = mode switch
        {
            ShellMode.Idle => 0.04f + _hand * 0.08f,
            ShellMode.Armed => 0.09f + (float)Math.Sin(time * 2.2) * 0.03f + _hand * 0.05f,
            ShellMode.Thinking => 0.16f + (float)Math.Sin(time * 1.6) * 0.06f,
            _ => Math.Max(targetAudio, _hand * 0.12f)
        };
        _audio += (target - _audio) * 0.18f;

        var geometry = mode is ShellMode.Thinking or ShellMode.Armed ? ShellMode.Listening : mode;
        var agentScreenX = _agentX + _panX;
        var agentScreenY = _agentY + _panY;
        var hideAgentHole = _intro is WelcomeIntroPhase.FormingWord or WelcomeIntroPhase.HoldingWord;
        DrawMesh(session, time, geometry, _audio, agentScreenX, agentScreenY, hideAgentHole);

        if (_intro is WelcomeIntroPhase.FormingWord or WelcomeIntroPhase.HoldingWord or WelcomeIntroPhase.MorphToCore)
            DrawWelcomeIntro(session, time, agentScreenX, agentScreenY);
        else
            DrawCore(session, time, geometry, _audio, agentScreenX, agentScreenY);
    }

    private void AdvanceIntro(double time, float width, float height)
    {
        if (_intro is WelcomeIntroPhase.None or WelcomeIntroPhase.Done)
            return;

        if (_introStartedAt < 0)
        {
            _introStartedAt = time;
            _phaseStartedAt = time;
            EnsureWordTargets(width, height);
            ScatterCoreForIntro();
        }

        var elapsed = time - _phaseStartedAt;
        switch (_intro)
        {
            case WelcomeIntroPhase.FormingWord when elapsed >= FormDurationSec:
                _intro = WelcomeIntroPhase.HoldingWord;
                _phaseStartedAt = time;
                WelcomeIntroPhaseChanged?.Invoke(WelcomeIntroPhase.HoldingWord);
                break;
            case WelcomeIntroPhase.HoldingWord when elapsed >= HoldDurationSec:
                _intro = WelcomeIntroPhase.MorphToCore;
                _phaseStartedAt = time;
                _morphFrom = [];
                _morphRank = [];
                WelcomeIntroPhaseChanged?.Invoke(WelcomeIntroPhase.MorphToCore);
                break;
            case WelcomeIntroPhase.MorphToCore when elapsed >= MorphDurationSec:
                _intro = WelcomeIntroPhase.Done;
                if (!_introCompletedRaised)
                {
                    _introCompletedRaised = true;
                    WelcomeIntroPhaseChanged?.Invoke(WelcomeIntroPhase.Done);
                    WelcomeIntroCompleted?.Invoke();
                }
                break;
        }
    }

    private void EnsureWordTargets(float width, float height)
    {
        if (_wordTargets.Length == _core.Length && _wordTargets.Length > 0)
            return;

        var sampled = WelcomeGlyph.SampleTargets(_core.Length, width, height);
        _wordTargets = sampled.ToArray();
    }

    private void ScatterCoreForIntro()
    {
        var rng = new Random(42);
        for (var i = 0; i < _core.Length; i++)
        {
            ref var point = ref _core[i];
            var angle = (float)(rng.NextDouble() * Math.PI * 2);
            var radius = _coreRadius * (0.2f + (float)rng.NextDouble() * 1.8f);
            point.X = _agentX + MathF.Cos(angle) * radius;
            point.Y = _agentY + MathF.Sin(angle) * radius;
            point.Size = 1.1f;
            point.Alpha = 0.15f;
        }
    }

    private void DrawWelcomeIntro(CanvasDrawingSession session, double time, float agentScreenX, float agentScreenY)
    {
        EnsureWordTargets(_width, _height);
        var phaseElapsed = (float)(time - _phaseStartedAt);
        var t = (float)time;

        if (_intro == WelcomeIntroPhase.MorphToCore && _morphFrom.Length != _core.Length)
            BeginMorphAssemble();

        var morphT = Math.Clamp(phaseElapsed / (float)MorphDurationSec, 0f, 1f);

        for (var i = 0; i < _core.Length; i++)
        {
            ref var point = ref _core[i];
            float targetX;
            float targetY;
            float targetSize;
            float targetAlpha;
            float lerp;

            if (_intro == WelcomeIntroPhase.MorphToCore)
            {
                ComputeAssembleMorphTarget(
                    i,
                    point,
                    agentScreenX,
                    agentScreenY,
                    t,
                    morphT,
                    out targetX,
                    out targetY,
                    out targetSize,
                    out targetAlpha,
                    out lerp);
            }
            else
            {
                var word = _wordTargets[i % _wordTargets.Length];
                var form = _intro == WelcomeIntroPhase.FormingWord
                    ? EaseOutCubic(Math.Clamp(phaseElapsed / (float)FormDurationSec, 0f, 1f))
                    : 1f;
                var breathX = MathF.Sin(t * 1.4f + i * 0.07f) * 1.2f;
                var breathY = MathF.Cos(t * 1.1f + i * 0.05f) * 0.8f;
                targetX = word.X + breathX * form * 0.15f;
                targetY = word.Y + breathY * form;
                targetSize = 1.25f + form * 0.45f;
                targetAlpha = 0.35f + form * 0.55f;
                lerp = _intro == WelcomeIntroPhase.FormingWord ? 0.12f + form * 0.16f : 0.28f;
            }

            point.X += (targetX - point.X) * lerp;
            point.Y += (targetY - point.Y) * lerp;
            point.Size += (targetSize - point.Size) * 0.22f;
            point.Alpha += (targetAlpha - point.Alpha) * 0.22f;

            var alpha = (byte)(Math.Clamp(point.Alpha, 0f, 1f) * 255f);
            session.FillCircle(point.X, point.Y, Math.Max(0.7f, point.Size), Color.FromArgb(alpha, 240, 242, 245));
        }
    }

    private void BeginMorphAssemble()
    {
        _morphFrom = new (float X, float Y)[_core.Length];
        for (var i = 0; i < _core.Length; i++)
            _morphFrom[i] = (_core[i].X, _core[i].Y);

        // Borda por ângulo; depois anéis internos (ondas) por ring + ângulo — mesma lógica sequencial.
        var order = Enumerable.Range(0, _core.Length)
            .OrderBy(i => _core[i].Boundary ? 0 : 1)
            .ThenBy(i => _core[i].Ring)
            .ThenBy(i => _core[i].Theta)
            .ToArray();

        _boundaryCount = order.Count(i => _core[i].Boundary);
        _morphRank = new int[_core.Length];
        for (var rank = 0; rank < order.Length; rank++)
            _morphRank[order[rank]] = rank;
    }

    private void ComputeAssembleMorphTarget(
        int index,
        in CorePoint point,
        float agentScreenX,
        float agentScreenY,
        float t,
        float morphT,
        out float targetX,
        out float targetY,
        out float targetSize,
        out float targetAlpha,
        out float lerp)
    {
        var from = _morphFrom.Length == _core.Length
            ? _morphFrom[index]
            : _wordTargets[index % _wordTargets.Length];
        var (coreX, coreY, coreSize, coreAlpha) = CoreHome(point, agentScreenX, agentScreenY, t);

        // Núcleo aglomerado: blob apertado no centro da bola.
        var seed = index * 2.399f;
        var clusterX = agentScreenX + MathF.Cos(seed) * 4.5f;
        var clusterY = agentScreenY + MathF.Sin(seed * 1.7f) * 4.5f;

        if (morphT < MorphGatherPortion)
        {
            var gather = EaseInOutCubic(morphT / MorphGatherPortion);
            targetX = from.X + (clusterX - from.X) * gather;
            targetY = from.Y + (clusterY - from.Y) * gather;
            targetSize = 1.55f - gather * 0.25f;
            targetAlpha = 0.92f - gather * 0.15f;
            lerp = 0.28f + gather * 0.12f;
            return;
        }

        var expandT = (morphT - MorphGatherPortion) / (1f - MorphGatherPortion);
        var n = Math.Max(1, _core.Length);
        var rank = _morphRank.Length == _core.Length ? _morphRank[index] : index;
        // Uma a uma, com leve overlap para não ficar travado.
        var start = rank / (float)n * 0.90f;
        var slot = Math.Max(0.045f, 1.8f / n);
        var localT = Math.Clamp((expandT - start) / slot, 0f, 1f);
        localT = EaseOutCubic(localT);

        if (localT <= 0.001f)
        {
            targetX = clusterX;
            targetY = clusterY;
            targetSize = 1.25f;
            targetAlpha = 0.75f;
            lerp = 0.35f;
            return;
        }

        targetX = clusterX + (coreX - clusterX) * localT;
        targetY = clusterY + (coreY - clusterY) * localT;
        targetSize = 1.25f + (coreSize - 1.25f) * localT;
        targetAlpha = 0.75f + (coreAlpha - 0.75f) * localT;
        lerp = 0.40f + localT * 0.12f;
    }

    private (float X, float Y, float Size, float Alpha) CoreHome(
        in CorePoint point,
        float agentScreenX,
        float agentScreenY,
        float t)
    {
        var radius = _coreRadius;
        if (point.Boundary)
        {
            var offset = MathF.Sin(t * 1.6f + point.Theta * 2f) * 1.4f;
            return (
                agentScreenX + MathF.Cos(point.Theta) * (radius + offset),
                agentScreenY + MathF.Sin(point.Theta) * (radius + offset),
                1.35f,
                0.62f);
        }

        var normX = point.HomeRelX;
        var maxHalf = MathF.Sqrt(Math.Max(0.02f, 1f - normX * normX));
        var envelope = MathF.Cos(normX * MathF.PI * 0.48f);
        var band = point.Ring % 3 - 1f;
        var wave = MathF.Sin(normX * MathF.PI * 2.2f + t * 1.8f + band * 0.9f) * 0.08f * envelope;
        var yPos = band * 0.14f * envelope + wave;
        var clamped = Math.Clamp(yPos, -maxHalf * 0.85f, maxHalf * 0.85f);
        return (
            agentScreenX + normX * (radius * 0.88f),
            agentScreenY + clamped * (radius * 0.88f),
            1.3f,
            0.48f);
    }

    private static float EaseOutCubic(float x)
    {
        var inv = 1f - x;
        return 1f - inv * inv * inv;
    }

    private static float EaseInCubic(float x)
    {
        return x * x * x;
    }

    private static float EaseInOutCubic(float x)
    {
        return x < 0.5f
            ? 4f * x * x * x
            : 1f - MathF.Pow(-2f * x + 2f, 3f) / 2f;
    }

    private void Ensure(float width, float height)
    {
        if (Math.Abs(width - _width) < 0.5f && Math.Abs(height - _height) < 0.5f && _mesh.Length > 0)
            return;

        _width = width;
        _height = height;
        _centerX = width / 2f;
        _centerY = height / 2f - 24f;
        // Posição mundial fixa do agente — o pan move a câmera, não a bola.
        _agentX = _centerX;
        _agentY = _centerY;
        _coreRadius = Math.Max(92f, Math.Min(width, height) * 0.21f);

        _spacing = width < 640 ? 36f : 44f;
        // Malha maior que a tela para wrap infinito sem buracos.
        _columns = (int)Math.Ceiling(width / _spacing) + 6;
        _rows = (int)Math.Ceiling(height / _spacing) + 6;
        _gridWidth = _columns * _spacing;
        _gridHeight = _rows * _spacing;
        var offsetX = (width - (_columns - 1) * _spacing) / 2f;
        var offsetY = (height - (_rows - 1) * _spacing) / 2f;
        var warpScale = _coreRadius * 1.55f;

        _mesh = new MeshPoint[_columns * _rows];
        for (var row = 0; row < _rows; row++)
        {
            for (var column = 0; column < _columns; column++)
            {
                var baseX = offsetX + column * _spacing;
                var baseY = offsetY + row * _spacing;
                var dx = _agentX - baseX;
                var dy = _agentY - baseY;
                var dist = MathF.Sqrt(dx * dx + dy * dy);
                var warp = MathF.Exp(-(dist * dist) / (2f * warpScale * warpScale));
                var pull = warp * 16f;
                var angle = MathF.Atan2(dy, dx);
                var index = row * _columns + column;
                _mesh[index] = new MeshPoint
                {
                    HomeX = baseX + MathF.Cos(angle) * pull,
                    HomeY = baseY + MathF.Sin(angle) * pull,
                    Dist = dist
                };
            }
        }

        var boundaryCount = width < 640 ? 100 : 140;
        var rings = width < 640 ? 7 : 9;
        var innerCount = 0;
        for (var ring = 1; ring <= rings; ring++)
            innerCount += Math.Max(12, ring * 15);

        _core = new CorePoint[boundaryCount + innerCount];
        for (var i = 0; i < boundaryCount; i++)
        {
            var theta = i / (float)boundaryCount * MathF.PI * 2f;
            _core[i] = new CorePoint
            {
                Boundary = true,
                Theta = theta,
                X = _agentX + MathF.Cos(theta) * _coreRadius,
                Y = _agentY + MathF.Sin(theta) * _coreRadius,
                Size = 1.35f,
                Alpha = 0.72f
            };
        }

        var cursor = boundaryCount;
        for (var ring = 1; ring <= rings; ring++)
        {
            var ratio = ring / (rings + 0.55f);
            var count = Math.Max(12, ring * 15);
            for (var j = 0; j < count; j++)
            {
                var theta = j / (float)count * MathF.PI * 2f + ring * 0.18f;
                var homeX = MathF.Cos(theta) * ratio;
                var homeY = MathF.Sin(theta) * ratio;
                _core[cursor++] = new CorePoint
                {
                    Ring = ring,
                    Theta = theta,
                    HomeRelX = homeX,
                    X = _agentX + homeX * _coreRadius,
                    Y = _agentY + homeY * _coreRadius,
                    Size = 1.4f,
                    Alpha = 0.65f
                };
            }
        }
    }

    private void DrawMesh(
        CanvasDrawingSession session,
        double time,
        ShellMode mode,
        float audio,
        float agentScreenX,
        float agentScreenY,
        bool hideAgentHole = false)
    {
        var radius = _coreRadius;
        var reach = Math.Max(_width, _height) * 0.52f;
        var hoverRadius = Math.Max(88f, Math.Min(_width, _height) * 0.16f);
        var hoverDepth = 14f + _hoverStrength * 10f;
        var rub = (float)(0.55 + 0.45 * Math.Sin(time * 7.5));
        var agentVisible = !hideAgentHole
            && agentScreenX > -radius * 1.2f
            && agentScreenX < _width + radius * 1.2f
            && agentScreenY > -radius * 1.2f
            && agentScreenY < _height + radius * 1.2f;

        for (var i = 0; i < _mesh.Length; i++)
        {
            ref var point = ref _mesh[i];
            var dx = point.HomeX - _agentX;
            var dy = point.HomeY - _agentY;
            var dist = MathF.Sqrt(dx * dx + dy * dy);
            if (dist < 0.001f)
                dist = 1f;

            var ripple = mode switch
            {
                ShellMode.Speaking => 1.5f + audio * 6.5f,
                ShellMode.Listening => -1.8f - audio * 2.5f,
                _ => 1f
            };
            var attenuation = MathF.Exp(-dist / reach);
            var wave = MathF.Sin(dist * 0.02f - (float)time * 1.8f) * ripple * attenuation;
            // Pan infinito: desloca e envolve no período da grade.
            var x = Wrap(point.HomeX + _panX + dx / dist * wave, -_spacing * 2f, _width + _spacing * 2f, _gridWidth);
            var y = Wrap(point.HomeY + _panY + dy / dist * wave, -_spacing * 2f, _height + _spacing * 2f, _gridHeight);

            // Hover: afunda a malha sob a mão e espalha levemente (como pressionar tecido).
            if (_hoverStrength > 0.02f)
            {
                var hx = x - _hoverX;
                var hy = y - _hoverY;
                var hdist = MathF.Sqrt(hx * hx + hy * hy);
                var falloff = MathF.Exp(-(hdist * hdist) / (2f * hoverRadius * hoverRadius));
                var influence = falloff * _hoverStrength;
                if (influence > 0.002f && hdist > 0.001f)
                {
                    var push = influence * hoverDepth;
                    x += hx / hdist * push;
                    y += hy / hdist * push + influence * 6f;
                }

                point.Hover = influence;
            }
            else
            {
                point.Hover = 0f;
            }

            point.X = x;
            point.Y = y;
        }

        for (var row = 0; row < _rows; row++)
        {
            for (var column = 0; column < _columns; column++)
            {
                var index = row * _columns + column;
                ref var point = ref _mesh[index];
                var screenDist = Distance(point.X, point.Y, agentScreenX, agentScreenY);
                // Longe do agente: malha contínua. Perto e visível: buraco da bola.
                if (agentVisible && screenDist < radius * 0.94f)
                    continue;

                var proximity = agentVisible
                    ? Math.Max(0, 1 - Math.Abs(screenDist - radius) / 210f)
                    : 0.35f;
                var hover = point.Hover;
                var baseAlpha = 0.04f + proximity * 0.065f + hover * (0.12f + rub * 0.08f);
                var whiten = hover * (0.35f + rub * 0.25f);
                var r = (byte)Math.Clamp(220 + whiten * 35f, 0, 255);
                var g = (byte)Math.Clamp(228 + whiten * 27f, 0, 255);
                var b = (byte)Math.Clamp(238 + whiten * 17f, 0, 255);
                var alpha = (byte)(Math.Clamp(baseAlpha, 0f, 0.55f) * 255f);
                var color = Color.FromArgb(alpha, r, g, b);
                var stroke = 0.55f + hover * 0.85f;

                if (column < _columns - 1)
                {
                    ref var right = ref _mesh[index + 1];
                    var rightDist = Distance(right.X, right.Y, agentScreenX, agentScreenY);
                    if ((!agentVisible || rightDist >= radius * 0.94f) && IsNear(point, right))
                        session.DrawLine(point.X, point.Y, right.X, right.Y, color, stroke);
                }

                if (row < _rows - 1)
                {
                    ref var down = ref _mesh[index + _columns];
                    var downDist = Distance(down.X, down.Y, agentScreenX, agentScreenY);
                    if ((!agentVisible || downDist >= radius * 0.94f) && IsNear(point, down))
                        session.DrawLine(point.X, point.Y, down.X, down.Y, color, stroke);
                }
            }
        }

        for (var i = 0; i < _mesh.Length; i++)
        {
            ref var point = ref _mesh[i];
            var screenDist = Distance(point.X, point.Y, agentScreenX, agentScreenY);
            if (agentVisible && screenDist < radius * 0.95f)
                continue;

            var proximity = agentVisible
                ? Math.Max(0, 1 - Math.Abs(screenDist - radius) / 190f)
                : 0.4f;
            var hover = point.Hover;
            var alpha = (byte)(Math.Clamp(0.14f + proximity * 0.24f + hover * 0.45f, 0f, 0.95f) * 255f);
            var size = 0.95f + hover * 1.35f;
            var whiten = hover * 0.5f;
            session.FillCircle(
                point.X,
                point.Y,
                size,
                Color.FromArgb(
                    alpha,
                    (byte)Math.Clamp(226 + whiten * 29f, 0, 255),
                    (byte)Math.Clamp(232 + whiten * 23f, 0, 255),
                    (byte)Math.Clamp(240 + whiten * 15f, 0, 255)));
        }
    }

    private void DrawCore(
        CanvasDrawingSession session,
        double time,
        ShellMode mode,
        float audio,
        float agentScreenX,
        float agentScreenY)
    {
        var radius = _coreRadius;
        // Agente fora da tela: não desenha a bola (só malha).
        if (agentScreenX < -radius * 1.4f
            || agentScreenX > _width + radius * 1.4f
            || agentScreenY < -radius * 1.4f
            || agentScreenY > _height + radius * 1.4f)
            return;

        var lerp = mode == ShellMode.Idle ? 0.12f : 0.25f;
        var t = (float)time;

        for (var i = 0; i < _core.Length; i++)
        {
            ref var point = ref _core[i];
            float targetX;
            float targetY;
            float targetSize;
            float targetAlpha;

            if (point.Boundary)
            {
                var offset = mode switch
                {
                    ShellMode.Listening => -4f - audio * 7f,
                    ShellMode.Speaking => MathF.Sin(point.Theta * 6f + t * 9f) * MathF.Cos(point.Theta * 3f - t * 5f) * (2f + audio * 8.5f),
                    _ => MathF.Sin(t * 1.6f + point.Theta * 2f) * 1.4f
                };
                targetX = agentScreenX + MathF.Cos(point.Theta) * (radius + offset);
                targetY = agentScreenY + MathF.Sin(point.Theta) * (radius + offset);
                targetSize = mode switch
                {
                    ShellMode.Listening => 1.45f,
                    ShellMode.Speaking => 1.4f + audio * 0.4f,
                    _ => 1.35f
                };
                targetAlpha = mode switch
                {
                    ShellMode.Listening => 0.85f,
                    ShellMode.Speaking => 0.78f + audio * 0.22f,
                    _ => 0.62f
                };
            }
            else
            {
                var normX = point.HomeRelX;
                var maxHalf = MathF.Sqrt(Math.Max(0.02f, 1f - normX * normX));
                var envelope = MathF.Cos(normX * MathF.PI * 0.48f);
                float yPos;
                float clamp = 0.85f;
                float scale = 0.88f;

                if (mode == ShellMode.Listening)
                {
                    var band = point.Ring % 4 - 1.5f;
                    var freq = 2.4f + MathF.Abs(band) * 1.1f;
                    var wave = MathF.Sin(normX * MathF.PI * freq - t * 5.5f + band) * (0.06f + audio * 0.52f) * envelope;
                    yPos = band * 0.09f * envelope + wave;
                    clamp = 0.86f;
                    scale = 0.86f;
                    targetSize = 1.35f + audio * 0.9f;
                    targetAlpha = 0.55f + audio * 0.45f;
                }
                else if (mode == ShellMode.Speaking)
                {
                    var band = point.Ring % 5 - 2f;
                    var freq = 2.6f + MathF.Abs(band) * 1.35f;
                    var phase = band * 1.05f + t * (7.5f + band * 1.3f);
                    var primary = MathF.Sin(normX * MathF.PI * freq + phase);
                    var secondary = MathF.Cos(normX * MathF.PI * (freq * 1.7f) - t * 10f) * 0.3f;
                    var amp = (0.12f + audio * 0.62f) * envelope;
                    yPos = band * 0.1f * envelope + (primary + secondary) * amp;
                    clamp = 0.88f;
                    var energy = MathF.Abs(primary) * audio;
                    targetSize = 1.3f + energy * 1.25f;
                    targetAlpha = 0.5f + energy * 0.5f;
                }
                else
                {
                    var band = point.Ring % 3 - 1f;
                    var wave = MathF.Sin(normX * MathF.PI * 2.2f + t * 1.8f + band * 0.9f) * 0.08f * envelope;
                    yPos = band * 0.14f * envelope + wave;
                    targetSize = 1.3f;
                    targetAlpha = 0.48f;
                }

                var clamped = Math.Clamp(yPos, -maxHalf * clamp, maxHalf * clamp);
                targetX = agentScreenX + normX * (radius * scale);
                targetY = agentScreenY + clamped * (radius * scale);
            }

            // Hover só afeta partículas do agente; o centro mundial permanece fixo.
            if (_hoverStrength > 0.02f)
            {
                var hx = targetX - _hoverX;
                var hy = targetY - _hoverY;
                var hdist = MathF.Sqrt(hx * hx + hy * hy);
                var hoverRadius = Math.Max(72f, Math.Min(_width, _height) * 0.13f);
                var influence = MathF.Exp(-(hdist * hdist) / (2f * hoverRadius * hoverRadius)) * _hoverStrength;
                if (influence > 0.01f && hdist > 0.001f)
                {
                    targetX += hx / hdist * influence * 4f;
                    targetY += hy / hdist * influence * 4f + influence * 2f;
                    targetSize += influence * 0.45f;
                    targetAlpha = Math.Clamp(targetAlpha + influence * 0.28f, 0f, 1f);
                }
            }

            point.X += (targetX - point.X) * lerp;
            point.Y += (targetY - point.Y) * lerp;
            point.Size += (targetSize - point.Size) * 0.2f;
            point.Alpha += (targetAlpha - point.Alpha) * 0.2f;

            var alpha = (byte)(Math.Clamp(point.Alpha, 0f, 1f) * 255f);
            session.FillCircle(point.X, point.Y, Math.Max(0.6f, point.Size), Color.FromArgb(alpha, 240, 242, 245));
        }
    }

    private bool IsNear(in MeshPoint a, in MeshPoint b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        var limit = _spacing * 2.4f;
        return dx * dx + dy * dy <= limit * limit;
    }

    private static float Distance(float x0, float y0, float x1, float y1)
    {
        var dx = x0 - x1;
        var dy = y0 - y1;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private static float Wrap(float value, float min, float max, float period)
    {
        if (period <= 1f)
            return value;

        var wrapped = value - period * MathF.Floor((value - min) / period);
        while (wrapped < min)
            wrapped += period;
        while (wrapped > max)
            wrapped -= period;
        return wrapped;
    }

    private struct MeshPoint
    {
        public float HomeX;
        public float HomeY;
        public float X;
        public float Y;
        public float Dist;
        public float Hover;
    }

    private struct CorePoint
    {
        public bool Boundary;
        public int Ring;
        public float Theta;
        public float HomeRelX;
        public float X;
        public float Y;
        public float Size;
        public float Alpha;
    }
}
