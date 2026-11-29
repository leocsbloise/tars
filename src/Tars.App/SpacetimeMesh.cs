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
    private float _coreRadius;
    private float _audio;

    public void Draw(CanvasDrawingSession session, float width, float height, double time, ShellMode mode, float targetAudio)
    {
        if (width < 2 || height < 2)
            return;

        Ensure(width, height);

        var target = mode switch
        {
            ShellMode.Idle => 0.04f,
            ShellMode.Armed => 0.09f + (float)Math.Sin(time * 2.2) * 0.03f,
            ShellMode.Thinking => 0.16f + (float)Math.Sin(time * 1.6) * 0.06f,
            _ => targetAudio
        };
        _audio += (target - _audio) * 0.18f;

        var geometry = mode is ShellMode.Thinking or ShellMode.Armed ? ShellMode.Listening : mode;
        DrawMesh(session, time, geometry, _audio);
        DrawCore(session, time, geometry, _audio);
    }

    private void Ensure(float width, float height)
    {
        if (Math.Abs(width - _width) < 0.5f && Math.Abs(height - _height) < 0.5f && _mesh.Length > 0)
            return;

        _width = width;
        _height = height;
        _centerX = width / 2f;
        _centerY = height / 2f - 24f;
        _coreRadius = Math.Max(92f, Math.Min(width, height) * 0.21f);

        var spacing = width < 640 ? 36f : 44f;
        _columns = (int)Math.Ceiling(width / spacing) + 2;
        _rows = (int)Math.Ceiling(height / spacing) + 2;
        var offsetX = (width - (_columns - 1) * spacing) / 2f;
        var offsetY = (height - (_rows - 1) * spacing) / 2f;
        var warpScale = _coreRadius * 1.55f;

        _mesh = new MeshPoint[_columns * _rows];
        for (var row = 0; row < _rows; row++)
        {
            for (var column = 0; column < _columns; column++)
            {
                var baseX = offsetX + column * spacing;
                var baseY = offsetY + row * spacing;
                var dx = _centerX - baseX;
                var dy = _centerY - baseY;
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
                X = _centerX + MathF.Cos(theta) * _coreRadius,
                Y = _centerY + MathF.Sin(theta) * _coreRadius,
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
                    X = _centerX + homeX * _coreRadius,
                    Y = _centerY + homeY * _coreRadius,
                    Size = 1.4f,
                    Alpha = 0.65f
                };
            }
        }
    }

    private void DrawMesh(CanvasDrawingSession session, double time, ShellMode mode, float audio)
    {
        var radius = _coreRadius;
        var reach = Math.Max(_width, _height) * 0.52f;

        for (var i = 0; i < _mesh.Length; i++)
        {
            ref var point = ref _mesh[i];
            var dx = point.HomeX - _centerX;
            var dy = point.HomeY - _centerY;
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
            point.X = point.HomeX + dx / dist * wave;
            point.Y = point.HomeY + dy / dist * wave;
        }

        for (var row = 0; row < _rows; row++)
        {
            for (var column = 0; column < _columns; column++)
            {
                var index = row * _columns + column;
                ref var point = ref _mesh[index];
                if (point.Dist < radius * 0.94f)
                    continue;

                var proximity = Math.Max(0, 1 - Math.Abs(point.Dist - radius) / 210f);
                var alpha = (byte)((0.04f + proximity * 0.065f) * 255f);
                var color = Color.FromArgb(alpha, 220, 228, 238);

                if (column < _columns - 1)
                {
                    ref var right = ref _mesh[index + 1];
                    if (right.Dist >= radius * 0.94f)
                        session.DrawLine(point.X, point.Y, right.X, right.Y, color, 0.55f);
                }

                if (row < _rows - 1)
                {
                    ref var down = ref _mesh[index + _columns];
                    if (down.Dist >= radius * 0.94f)
                        session.DrawLine(point.X, point.Y, down.X, down.Y, color, 0.55f);
                }
            }
        }

        for (var i = 0; i < _mesh.Length; i++)
        {
            ref var point = ref _mesh[i];
            if (point.Dist < radius * 0.95f)
                continue;

            var proximity = Math.Max(0, 1 - Math.Abs(point.Dist - radius) / 190f);
            var alpha = (byte)((0.14f + proximity * 0.24f) * 255f);
            session.FillCircle(point.X, point.Y, 0.95f, Color.FromArgb(alpha, 226, 232, 240));
        }
    }

    private void DrawCore(CanvasDrawingSession session, double time, ShellMode mode, float audio)
    {
        var radius = _coreRadius;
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
                targetX = _centerX + MathF.Cos(point.Theta) * (radius + offset);
                targetY = _centerY + MathF.Sin(point.Theta) * (radius + offset);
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
                targetX = _centerX + normX * (radius * scale);
                targetY = _centerY + clamped * (radius * scale);
            }

            point.X += (targetX - point.X) * lerp;
            point.Y += (targetY - point.Y) * lerp;
            point.Size += (targetSize - point.Size) * 0.2f;
            point.Alpha += (targetAlpha - point.Alpha) * 0.2f;

            var alpha = (byte)(Math.Clamp(point.Alpha, 0f, 1f) * 255f);
            session.FillCircle(point.X, point.Y, Math.Max(0.6f, point.Size), Color.FromArgb(alpha, 240, 242, 245));
        }
    }

    private struct MeshPoint
    {
        public float HomeX;
        public float HomeY;
        public float X;
        public float Y;
        public float Dist;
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
