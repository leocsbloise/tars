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

internal sealed class SpacetimeMesh
{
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

    public void SetPanTarget(float panX, float panY)
    {
        _targetPanX = panX;
        _targetPanY = panY;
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

        _panX += (_targetPanX - _panX) * 0.22f;
        _panY += (_targetPanY - _panY) * 0.22f;

        var presence = Math.Clamp(handPresence, 0f, 1f);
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
        DrawMesh(session, time, geometry, _audio, agentScreenX, agentScreenY);
        DrawCore(session, time, geometry, _audio, agentScreenX, agentScreenY);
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
        float agentScreenY)
    {
        var radius = _coreRadius;
        var reach = Math.Max(_width, _height) * 0.52f;
        var hoverRadius = Math.Max(88f, Math.Min(_width, _height) * 0.16f);
        var hoverDepth = 14f + _hoverStrength * 10f;
        var rub = (float)(0.55 + 0.45 * Math.Sin(time * 7.5));
        var agentVisible = agentScreenX > -radius * 1.2f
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
