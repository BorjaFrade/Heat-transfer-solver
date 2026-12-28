using Avalonia.Platform;
using SkiaSharp;

namespace HeatEditor.App;

static class Inferno
{
    static readonly int[] Stops = [0x000004, 0x280b54, 0x65156e, 0x9f2a63, 0xd44842, 0xf57d15, 0xfac127, 0xfcffa4];
    public static readonly SKColor[] Palette = Enumerable.Range(0, 256).Select(i =>
    {
        double t = (.13 + .84 * i / 255) * 7;
        int a = (int)t;
        byte Channel(int shift)
        {
            int x = (Stops[a] >> shift) & 255, y = (Stops[a + 1] >> shift) & 255;
            return (byte)Math.Floor(x + (y - x) * (t - a) + .5);
        }
        return new SKColor(Channel(16), Channel(8), Channel(0));
    }).ToArray();
    public static SKColor Get(double v, double lo, double hi) => Palette[Math.Clamp((int)Math.Round(255 * (v - lo) / (hi - lo)), 0, 255)];
}

sealed partial class PlateView
{
    static readonly SKTypeface Face = SKTypeface.FromStream(AssetLoader.Open(new Uri(Assets + "Onest.ttf")));
    Position? dragged;
    bool[]? solid;
    partial void PaintHeat(SKCanvas c, SKRect rect)
    {
        int nx = p.Nx, ny = p.Ny;
        var (lo, hi) = vm.Range;
        if (solid == null)
        {
            solid = new bool[nx * ny];
            for (int j = 0; j < solid.Length; j++) solid[j] = p.Solid(p.Center(j));
        }
        var values = vm.Frame == null ? Enumerable.Repeat(p.Initial, nx * ny).ToArray() : vm.Frame.Temperature.AsSpan(vm.SliceIndex * p.Plane, p.Plane).ToArray();
        if (vm.Frame == null)
            foreach (var point in p.Points) if (p.Slice(point.Position.Z) == vm.SliceIndex) values[p.Index(point.Position) % p.Plane] = point.Temperature;
        // Extrapolate only for rendering. Bilinear filtering at a curved hole
        // should sample adjacent solid temperatures rather than the initial field.
        var valid = solid.ToArray();
        for (int pass = 0; pass < 2; pass++)
        {
            var old = valid.ToArray();
            for (int j = 0; j < old.Length; j++)
            {
                if (old[j]) continue;
                double sum = 0; int count = 0;
                void Take(int q) { if (old[q]) { sum += values[q]; count++; } }
                if (j % nx > 0) Take(j - 1);
                if (j % nx < nx - 1) Take(j + 1);
                if (j >= nx) Take(j - nx);
                if (j < old.Length - nx) Take(j + nx);
                if (count > 0) { values[j] = sum / count; valid[j] = true; }
            }
        }
        using var bitmap = new SKBitmap(nx, ny);
        var pixels = new SKColor[values.Length];
        for (int j = 0; j < pixels.Length; j++) pixels[j] = Inferno.Get(values[j], lo, hi);
        bitmap.Pixels = pixels;
        using var image = SKImage.FromBitmap(bitmap);
        using var paint = new SKPaint { BlendMode = SKBlendMode.SrcIn };
        c.DrawImage(image, rect, new SKSamplingOptions(SKFilterMode.Linear), paint);
        if (!vm.Contours || vm.Frame == null) return;
        using var path = new SKPath();
        Span<int> corners = stackalloc int[4];
        Span<SKPoint> hits = stackalloc SKPoint[4];
        // March clockwise around each square of four cell centres.
        for (int n = 1; n < 12; n++)
        {
            double level = lo + (hi - lo) * n / 12;
            for (int j = 0; j < ny - 1; j++) for (int i = 0; i < nx - 1; i++)
            {
                int k = j * nx + i;
                corners[0] = k; corners[1] = k + 1; corners[2] = k + nx + 1; corners[3] = k + nx;
                if (!valid[k] || !valid[k + 1] || !valid[k + nx] || !valid[k + nx + 1]) continue;
                int count = 0;
                for (int e = 0; e < 4; e++)
                {
                    int a = corners[e], b = corners[(e + 1) % 4];
                    double v = values[a] - level, w = values[b] - level;
                    if ((v < 0) == (w < 0)) continue;
                    double f = v / (v - w);
                    hits[count++] = new((float)((a % nx + .5 + (b % nx - a % nx) * f) * p.Cell),
                        (float)((a / nx + .5 + (b / nx - a / nx) * f) * p.Cell));
                }
                for (int e = 0; e < count; e += 2) { path.MoveTo(hits[e]); path.LineTo(hits[e + 1]); }
            }
        }
        using var line = new SKPaint
        {
            IsAntialias = true,
            Color = SKColors.White.WithAlpha(140),
            BlendMode = SKBlendMode.SrcATop,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)(1.25 / zoom)
        };
        c.DrawPath(path, line);
    }

    partial void PaintProbes(SKCanvas c)
    {
        using var pen = new SKPaint { IsAntialias = true };
        using var font = new SKFont(Face, 19);
        for (int i = 0; i < p.Probes.Length; i++)
        {
            var q = probe == i && dragged is Position pos ? pos : p.Probes[i];
            if (p.Slice(q.Z) != vm.SliceIndex) continue;
            var point = Pixel(q.X, q.Y);
            pen.Color = SKColor.Parse(p.ProbeColors[i]); c.DrawCircle(point, 18, pen);
            pen.Color = C(PanelColor); c.DrawCircle(point, 15, pen);
            pen.Color = C(Fg); c.DrawText(p.ProbeNames[i][..Math.Min(2, p.ProbeNames[i].Length)], point.X, point.Y + 6, SKTextAlign.Center, font, pen);
        }
    }
    partial void ProbeDrag(Position q, bool finish)
    {
        dragged = new(Math.Clamp(q.X, 0, p.Width), p.OneDimensional ? p.Height / 2 : Math.Clamp(q.Y, 0, p.Height), vm.SliceZ);
        if (finish) vm.MoveProbe(probe, dragged.Value);
        else Repaint();
    }
    partial void Readout(Position q, ref string text)
    {
        if (vm.Temperature(q) is double value) text += $"   ·   {value:F1} °C";
    }
}
