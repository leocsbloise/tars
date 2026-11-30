using System.Numerics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Windows.Graphics.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;

namespace Tars.App.Vision;

/// <summary>
/// MediaPipe Hand Landmarker (OpenCV Zoo ONNX): palm detector → 21 landmarks → gesto.
/// </summary>
internal sealed class HandLandmarker : IDisposable
{
    private const int PalmSize = 192;
    private const int HandSize = 224;
    private const float PalmScoreThreshold = 0.55f;
    private const float HandConfThreshold = 0.55f;
    private const float NmsThreshold = 0.3f;

    private readonly InferenceSession _palm;
    private readonly InferenceSession _hand;
    private readonly float[] _anchors; // xy pairs, length 2016*2
    private bool _disposed;

    public HandLandmarker(string modelsDirectory)
    {
        var palmPath = Path.Combine(modelsDirectory, "palm_detection_mediapipe.onnx");
        var handPath = Path.Combine(modelsDirectory, "handpose_estimation_mediapipe.onnx");
        if (!File.Exists(palmPath) || !File.Exists(handPath))
            throw new FileNotFoundException("Modelos MediaPipe ausentes em Assets/Models.");

        // DirectML (GPU); captura da câmera permanece na resolução nativa.
        _palm = CreateSession(palmPath);
        _hand = CreateSession(handPath);
        _anchors = BuildAnchors();
    }

    private static InferenceSession CreateSession(string modelPath)
    {
        try
        {
            var dml = CreateSessionOptions(preferDirectMl: true);
            return new InferenceSession(modelPath, dml);
        }
        catch
        {
            // Sem DirectML (driver/GPU): CPU.
            return new InferenceSession(modelPath, CreateSessionOptions(preferDirectMl: false));
        }
    }

    private static SessionOptions CreateSessionOptions(bool preferDirectMl)
    {
        var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            InterOpNumThreads = 1,
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4)
        };

        if (preferDirectMl)
            options.AppendExecutionProvider_DML(0);

        return options;
    }

    public static string ResolveModelsDirectory()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "Assets", "Models"),
            Path.Combine(baseDir, "Models"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "Assets", "Models"))
        };

        return candidates.FirstOrDefault(Directory.Exists)
            ?? Path.Combine(baseDir, "Assets", "Models");
    }

    public HandFeatures Detect(SoftwareBitmap bitmap, bool mirror)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (bitmap.PixelWidth < 32 || bitmap.PixelHeight < 32)
            return HandFeatures.Empty with { FrameAspect = bitmap.PixelWidth / (float)Math.Max(1, bitmap.PixelHeight) };

        var width = bitmap.PixelWidth;
        var height = bitmap.PixelHeight;
        var frameAspect = width / (float)height;
        var pixels = new byte[4 * width * height];
        bitmap.CopyToBuffer(pixels.AsBuffer());

        var palms = DetectPalms(pixels, width, height);
        if (palms.Count == 0)
            return HandFeatures.Empty with { FrameAspect = frameAspect };

        // Melhor palm (score).
        palms.Sort((a, b) => b.Score.CompareTo(a.Score));
        var pose = EstimatePose(pixels, width, height, palms[0]);
        if (pose is null)
            return HandFeatures.Empty with { FrameAspect = frameAspect, PresenceScore = palms[0].Score };

        var (landmarks, conf) = pose.Value;
        var extended = CountExtendedFingers(landmarks);
        var pinch = MeasurePinch(landmarks);
        var hint = pinch >= 0.55f
            ? RecognizedGesture.None
            : extended >= 3
                ? RecognizedGesture.OpenPalm
                : extended <= 1
                    ? RecognizedGesture.ClosedFist
                    : RecognizedGesture.None;

        var minX = landmarks.Min(p => p.X);
        var maxX = landmarks.Max(p => p.X);
        var minY = landmarks.Min(p => p.Y);
        var maxY = landmarks.Max(p => p.Y);
        var padX = (maxX - minX) * 0.12f;
        var padY = (maxY - minY) * 0.12f;
        minX = Math.Clamp(minX - padX, 0, width - 1);
        maxX = Math.Clamp(maxX + padX, 0, width - 1);
        minY = Math.Clamp(minY - padY, 0, height - 1);
        maxY = Math.Clamp(maxY + padY, 0, height - 1);

        var boxW = Math.Max(1f, maxX - minX);
        var boxH = Math.Max(1f, maxY - minY);
        var centerX = (minX + maxX) * 0.5f / width;
        var centerY = (minY + maxY) * 0.5f / height;
        var boundX = minX / width;
        var boundY = minY / height;
        var boundW = boxW / width;
        var boundH = boxH / height;
        var area = (boxW * boxH) / (width * height);
        var aspect = boxW / boxH;
        var fill = 0.35f + extended / 10f;
        var topHeavy = extended / 5f;

        if (mirror)
        {
            centerX = 1f - centerX;
            boundX = 1f - (boundX + boundW);
        }

        return new HandFeatures(
            true,
            centerX,
            centerY,
            Math.Clamp(area * 2.2f, 0.05f, 1f),
            Math.Clamp(aspect, 0.2f, 3f),
            Math.Clamp(fill, 0f, 1f),
            Math.Clamp(topHeavy, 0f, 1f),
            boundX,
            boundY,
            boundW,
            boundH,
            frameAspect,
            extended,
            extended,
            conf,
            hint,
            pinch);
    }

    private List<PalmDetection> DetectPalms(byte[] bgra, int width, int height)
    {
        var (tensor, padLeft, padTop, scale) = LetterboxRgb(bgra, width, height, PalmSize);
        using var results = _palm.Run([NamedOnnxValue.CreateFromTensor("input_1", tensor)]);
        var outputs = results.ToList();
        var boxes = outputs[0].AsTensor<float>();   // [1,2016,18]
        var scores = outputs[1].AsTensor<float>();  // [1,2016,1]

        var candidates = new List<PalmDetection>(32);
        for (var i = 0; i < 2016; i++)
        {
            var logit = scores[0, i, 0];
            var score = 1f / (1f + MathF.Exp(-logit));
            if (score < PalmScoreThreshold)
                continue;

            var ax = _anchors[i * 2];
            var ay = _anchors[i * 2 + 1];
            var dx = boxes[0, i, 0] / PalmSize;
            var dy = boxes[0, i, 1] / PalmSize;
            var dw = boxes[0, i, 2] / PalmSize;
            var dh = boxes[0, i, 3] / PalmSize;
            var x1 = (dx - dw * 0.5f + ax) * scale - padLeft;
            var y1 = (dy - dh * 0.5f + ay) * scale - padTop;
            var x2 = (dx + dw * 0.5f + ax) * scale - padLeft;
            var y2 = (dy + dh * 0.5f + ay) * scale - padTop;

            var landmarks = new Vector2[7];
            for (var j = 0; j < 7; j++)
            {
                var lx = boxes[0, i, 4 + j * 2] / PalmSize + ax;
                var ly = boxes[0, i, 5 + j * 2] / PalmSize + ay;
                landmarks[j] = new Vector2(lx * scale - padLeft, ly * scale - padTop);
            }

            candidates.Add(new PalmDetection(x1, y1, x2, y2, score, landmarks));
        }

        return NonMaxSuppression(candidates);
    }

    private (Vector3[] Landmarks, float Confidence)? EstimatePose(byte[] bgra, int width, int height, PalmDetection palm)
    {
        // Crop ampliado a partir do bbox da palm (sem rotação completa — mãos de frente à câmera).
        var bw = palm.X2 - palm.X1;
        var bh = palm.Y2 - palm.Y1;
        var cx = (palm.X1 + palm.X2) * 0.5f;
        var cy = (palm.Y1 + palm.Y2) * 0.5f - bh * 0.2f;
        var side = Math.Max(bw, bh) * 2.6f;
        var x0 = (int)MathF.Floor(cx - side * 0.5f);
        var y0 = (int)MathF.Floor(cy - side * 0.5f);
        var x1 = (int)MathF.Ceiling(cx + side * 0.5f);
        var y1 = (int)MathF.Ceiling(cy + side * 0.5f);

        var tensor = CropResizeRgb(bgra, width, height, x0, y0, x1, y1, HandSize);
        using var results = _hand.Run([NamedOnnxValue.CreateFromTensor("input_1", tensor)]);
        var outputs = results.ToList();
        var landmarkTensor = outputs[0].AsTensor<float>(); // [1,63]
        var conf = outputs[1].AsTensor<float>()[0, 0];
        if (conf < HandConfThreshold)
            return null;

        var cropW = Math.Max(1, x1 - x0);
        var cropH = Math.Max(1, y1 - y0);
        var scale = Math.Max(cropW, cropH) / (float)HandSize;
        // O modelo devolve landmarks relativos ao centro do crop 224x224.
        var landmarks = new Vector3[21];
        for (var i = 0; i < 21; i++)
        {
            var lx = landmarkTensor[0, i * 3];
            var ly = landmarkTensor[0, i * 3 + 1];
            var lz = landmarkTensor[0, i * 3 + 2];
            var px = (lx - HandSize * 0.5f) * scale + (x0 + x1) * 0.5f;
            var py = (ly - HandSize * 0.5f) * scale + (y0 + y1) * 0.5f;
            landmarks[i] = new Vector3(px, py, lz * scale);
        }

        return (landmarks, conf);
    }

    private static int CountExtendedFingers(Vector3[] lm)
    {
        // tip, pip, mcp
        var fingers = new (int Tip, int Pip, int Mcp)[]
        {
            (8, 6, 5),
            (12, 10, 9),
            (16, 14, 13),
            (20, 18, 17)
        };

        var count = 0;
        foreach (var (tip, pip, mcp) in fingers)
        {
            var tipDist = Vector2.Distance(new Vector2(lm[tip].X, lm[tip].Y), new Vector2(lm[mcp].X, lm[mcp].Y));
            var pipDist = Vector2.Distance(new Vector2(lm[pip].X, lm[pip].Y), new Vector2(lm[mcp].X, lm[mcp].Y));
            if (tipDist > pipDist * 1.15f)
                count++;
        }

        // Polegar: tip vs ip relativo ao wrist/cmc.
        var thumbTip = Vector2.Distance(new Vector2(lm[4].X, lm[4].Y), new Vector2(lm[2].X, lm[2].Y));
        var thumbIp = Vector2.Distance(new Vector2(lm[3].X, lm[3].Y), new Vector2(lm[2].X, lm[2].Y));
        if (thumbTip > thumbIp * 1.1f)
            count++;

        return count;
    }

    private static float MeasurePinch(Vector3[] lm)
    {
        var thumb = new Vector2(lm[4].X, lm[4].Y);
        var index = new Vector2(lm[8].X, lm[8].Y);
        var wrist = new Vector2(lm[0].X, lm[0].Y);
        var middle = new Vector2(lm[9].X, lm[9].Y);
        var handSize = Math.Max(28f, Vector2.Distance(wrist, middle));
        var gap = Vector2.Distance(thumb, index) / handSize;
        // gap pequeno → pinça forte (1). gap largo → 0.
        return Math.Clamp(1f - (gap - 0.12f) / 0.38f, 0f, 1f);
    }

    private static (DenseTensor<float> Tensor, float PadLeft, float PadTop, float Scale) LetterboxRgb(
        byte[] bgra, int width, int height, int size)
    {
        var scale = Math.Min(size / (float)width, size / (float)height);
        var newW = Math.Max(1, (int)(width * scale));
        var newH = Math.Max(1, (int)(height * scale));
        var padLeft = (size - newW) / 2;
        var padTop = (size - newH) / 2;

        var tensor = new DenseTensor<float>([1, size, size, 3]);
        for (var y = 0; y < size; y++)
        {
            var sy = (int)((y - padTop) / scale);
            for (var x = 0; x < size; x++)
            {
                var sx = (int)((x - padLeft) / scale);
                float r = 0, g = 0, b = 0;
                if ((uint)sx < (uint)width && (uint)sy < (uint)height)
                {
                    var i = (sy * width + sx) * 4;
                    b = bgra[i] / 255f;
                    g = bgra[i + 1] / 255f;
                    r = bgra[i + 2] / 255f;
                }

                tensor[0, y, x, 0] = r;
                tensor[0, y, x, 1] = g;
                tensor[0, y, x, 2] = b;
            }
        }

        // pad_bias no OpenCV é em coords da imagem original: pad / ratio
        return (tensor, padLeft / scale, padTop / scale, Math.Max(width, height));
    }

    private static DenseTensor<float> CropResizeRgb(
        byte[] bgra, int width, int height, int x0, int y0, int x1, int y1, int size)
    {
        var tensor = new DenseTensor<float>([1, size, size, 3]);
        var srcW = Math.Max(1, x1 - x0);
        var srcH = Math.Max(1, y1 - y0);
        for (var y = 0; y < size; y++)
        {
            var sy = y0 + (int)(y * (srcH / (float)size));
            for (var x = 0; x < size; x++)
            {
                var sx = x0 + (int)(x * (srcW / (float)size));
                float r = 0, g = 0, b = 0;
                if ((uint)sx < (uint)width && (uint)sy < (uint)height)
                {
                    var i = (sy * width + sx) * 4;
                    b = bgra[i] / 255f;
                    g = bgra[i + 1] / 255f;
                    r = bgra[i + 2] / 255f;
                }

                tensor[0, y, x, 0] = r;
                tensor[0, y, x, 1] = g;
                tensor[0, y, x, 2] = b;
            }
        }

        return tensor;
    }

    private static List<PalmDetection> NonMaxSuppression(List<PalmDetection> boxes)
    {
        boxes.Sort((a, b) => b.Score.CompareTo(a.Score));
        var kept = new List<PalmDetection>();
        var suppressed = new bool[boxes.Count];
        for (var i = 0; i < boxes.Count; i++)
        {
            if (suppressed[i])
                continue;
            kept.Add(boxes[i]);
            for (var j = i + 1; j < boxes.Count; j++)
            {
                if (suppressed[j])
                    continue;
                if (IoU(boxes[i], boxes[j]) > NmsThreshold)
                    suppressed[j] = true;
            }
        }

        return kept;
    }

    private static float IoU(PalmDetection a, PalmDetection b)
    {
        var x1 = Math.Max(a.X1, b.X1);
        var y1 = Math.Max(a.Y1, b.Y1);
        var x2 = Math.Min(a.X2, b.X2);
        var y2 = Math.Min(a.Y2, b.Y2);
        var inter = Math.Max(0, x2 - x1) * Math.Max(0, y2 - y1);
        var uni = a.Area + b.Area - inter;
        return uni <= 0 ? 0 : inter / uni;
    }

    private static float[] BuildAnchors()
    {
        var list = new List<float>(2016 * 2);
        foreach (var stride in new[] { 8, 16, 16, 16 })
        {
            var grid = PalmSize / stride;
            for (var y = 0; y < grid; y++)
            for (var x = 0; x < grid; x++)
            for (var a = 0; a < 2; a++)
            {
                list.Add((x + 0.5f) / grid);
                list.Add((y + 0.5f) / grid);
            }
        }

        return list.ToArray();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _palm.Dispose();
        _hand.Dispose();
    }

    private readonly record struct PalmDetection(
        float X1, float Y1, float X2, float Y2, float Score, Vector2[] Landmarks)
    {
        public float Area => Math.Max(0, X2 - X1) * Math.Max(0, Y2 - Y1);
    }
}
