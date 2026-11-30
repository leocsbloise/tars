using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

// T formado por bolinhas — estética da malha Tars (fundo escuro, pontos claros).
var outDir = args.Length > 0
    ? args[0]
    : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Tars.App", "Assets", "Icons"));
Directory.CreateDirectory(outDir);

var sizes = new[] { 16, 24, 32, 48, 64, 128, 256, 512 };
var pngs = new Dictionary<int, byte[]>();

foreach (var size in sizes)
{
    using var bmp = RenderT(size);
    using var ms = new MemoryStream();
    bmp.Save(ms, ImageFormat.Png);
    pngs[size] = ms.ToArray();
    var pngPath = Path.Combine(outDir, $"tars-{size}.png");
    await File.WriteAllBytesAsync(pngPath, pngs[size]);
    Console.WriteLine($"wrote {pngPath}");
}

// Master PNG + ICO multi-size
await File.WriteAllBytesAsync(Path.Combine(outDir, "tars.png"), pngs[512]);
var icoPath = Path.Combine(outDir, "tars.ico");
WriteIco(icoPath, new[] { 16, 24, 32, 48, 64, 128, 256 }.Select(s => pngs[s]).ToArray(), new[] { 16, 24, 32, 48, 64, 128, 256 });
Console.WriteLine($"wrote {icoPath}");

static Bitmap RenderT(int size)
{
    var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    using var g = Graphics.FromImage(bmp);
    g.SmoothingMode = SmoothingMode.AntiAlias;
    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    g.Clear(Color.FromArgb(255, 8, 9, 12)); // #08090C

    // Grade do T: barra superior 7 cols, haste 3 cols centrada × 6 rows
    // Coordenadas lógicas em células [0..6] x [0..7]
    var cells = new List<(int cx, int cy)>();
    for (var x = 0; x <= 6; x++)
        cells.Add((x, 0));
    for (var y = 1; y <= 6; y++)
        cells.Add((3, y));

    // Margem e espaçamento
    var pad = size * 0.14f;
    var usable = size - 2 * pad;
    var cell = usable / 6f;
    var radius = Math.Max(0.9f, cell * 0.28f);

    using var brush = new SolidBrush(Color.FromArgb(255, 236, 240, 245)); // ~#ECF0F5
    using var glow = new SolidBrush(Color.FromArgb(55, 180, 200, 220));

    foreach (var (cx, cy) in cells)
    {
        var px = pad + cx * cell;
        var py = pad + cy * cell;
        // glow leve
        g.FillEllipse(glow, px - radius * 1.55f, py - radius * 1.55f, radius * 3.1f, radius * 3.1f);
        g.FillEllipse(brush, px - radius, py - radius, radius * 2f, radius * 2f);
    }

    return bmp;
}

static void WriteIco(string path, byte[][] pngFrames, int[] sizes)
{
    // ICO com PNG embutido (Vista+)
    using var fs = File.Create(path);
    using var bw = new BinaryWriter(fs);
    bw.Write((ushort)0); // reserved
    bw.Write((ushort)1); // icon
    bw.Write((ushort)pngFrames.Length);

    var offset = 6 + 16 * pngFrames.Length;
    for (var i = 0; i < pngFrames.Length; i++)
    {
        var s = sizes[i];
        bw.Write((byte)(s >= 256 ? 0 : s));
        bw.Write((byte)(s >= 256 ? 0 : s));
        bw.Write((byte)0);
        bw.Write((byte)0);
        bw.Write((ushort)1);
        bw.Write((ushort)32);
        bw.Write(pngFrames[i].Length);
        bw.Write(offset);
        offset += pngFrames[i].Length;
    }

    foreach (var png in pngFrames)
        bw.Write(png);
}
