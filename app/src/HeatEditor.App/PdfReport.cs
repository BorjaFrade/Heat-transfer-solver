using System.Globalization;
using Avalonia.Platform;
using SkiaSharp;

namespace HeatEditor.App;

/// Draws a report as an A4 PDF. Text and curves are vectors.
sealed class PdfReport : IDisposable
{
    const float Width = 595, Height = 842, Left = 50, Right = Width - 50, Top = 54, Bottom = Height - 56;
    static readonly SKColor Black = SKColor.Parse("#1C1722"), Grey = SKColor.Parse("#6B6472"), Pale = SKColor.Parse("#E4DFE8"), Red = SKColor.Parse("#B02A5F");
    static readonly SKTypeface Face = SKTypeface.FromStream(AssetLoader.Open(new Uri(Assets + "Onest.ttf")));
    readonly List<SKPicture> pages = [];
    readonly ReportData data;
    readonly Plate p;
    SKPictureRecorder recorder = new();
    SKCanvas canvas;
    float y = Top;

    PdfReport(ReportData d) { data = d; p = d.Plate; canvas = recorder.BeginRecording(new(0, 0, Width, Height)); }
    public void Dispose() { recorder.Dispose(); foreach (var page in pages) page.Dispose(); }

    public static int Write(Stream stream, ReportData data)
    {
        using var report = new PdfReport(data);
        report.Compose();
        report.EndPage();
        var info = new SKDocumentPdfMetadata(300) { Title = data.Title, Author = data.Author, Creator = "HeatSim " + ReportData.Version, Producer = "HeatSim", Creation = data.Date, Modified = data.Date };
        using var document = SKDocument.CreatePdf(stream, info) ?? throw new InvalidOperationException("PDF output is not available.");
        for (int i = 0; i < report.pages.Count; i++)
        {
            var c = document.BeginPage(Width, Height);
            c.DrawPicture(report.pages[i]);
            Text(c, $"HeatSim {ReportData.Version}  ·  {data.Title}", Left, Height - 30, 8, Grey);
            Text(c, $"Page {i + 1} of {report.pages.Count}", Right, Height - 30, 8, Grey, align: SKTextAlign.Right);
            document.EndPage();
        }
        document.Close();
        return report.pages.Count;
    }

    // Layout.
    static string N(double v, string format = "G5") => double.IsFinite(v) ? (v == 0 ? 0 : v).ToString(format, CultureInfo.InvariantCulture) : "—";
    static string T(double v) => N(v, "F2") + " °C";
    static void Text(SKCanvas c, string text, float x, float y, float size, SKColor? color = null, bool bold = false, SKTextAlign align = SKTextAlign.Left)
    {
        using var font = new SKFont(Face, size) { Embolden = bold, Subpixel = true };
        using var paint = new SKPaint { Color = color ?? Black, IsAntialias = true };
        c.DrawText(text, x, y, align, font, paint);
    }
    static float Measure(string text, float size) { using var font = new SKFont(Face, size); return font.MeasureText(text); }
    static List<string> Wrap(string text, float size, float width)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Replace("\r", "").Split('\n'))
        {
            string line = "";
            foreach (var word in paragraph.Split(' '))
            {
                string next = line == "" ? word : line + " " + word;
                if (line != "" && Measure(next, size) > width) { lines.Add(line); next = word; }
                // A word longer than the column is cut.
                while (Measure(next, size) > width && next.Length > 1)
                {
                    int n = next.Length; while (n > 1 && Measure(next[..n], size) > width) n--;
                    lines.Add(next[..n]); next = next[n..];
                }
                line = next;
            }
            lines.Add(line);
        }
        return lines;
    }
    void EndPage() { pages.Add(recorder.EndRecording()); recorder.Dispose(); recorder = new(); canvas = recorder.BeginRecording(new(0, 0, Width, Height)); y = Top; }
    void Need(float height) { if (y + height > Bottom) EndPage(); }
    /// `next` is the height that has to follow the title on the same page.
    void Heading(string text, float next = 60)
    {
        Need(42 + next); y += y > Top ? 20 : 0;
        Text(canvas, text, Left, y + 10, 13.5f, Red, true);
        y += 22;
    }
    void Paragraph(string text, float size = 9.5f, SKColor? color = null)
    {
        foreach (var line in Wrap(text, size, Right - Left)) { Need(size * 1.5f); Text(canvas, line, Left, y + size, size, color); y += size * 1.5f; }
        y += 4;
    }
    /// Rows of text. Negative widths align to the right.
    void Table(string[]? head, IReadOnlyList<string[]> rows, float[] widths, int strong = -1)
    {
        const float size = 8.6f, pad = 5;
        float total = widths.Sum(Math.Abs), k = (Right - Left) / total;
        void Row(string[] cells, bool title, bool bold)
        {
            var wrapped = cells.Select((c, i) => Wrap(c, size, Math.Abs(widths[i]) * k - 2 * pad)).ToArray();
            float height = wrapped.Max(w => w.Count) * size * 1.35f + 6;
            if (y + height > Bottom) { EndPage(); if (head != null && !title) Row(head, true, true); }
            if (title) { using var fill = new SKPaint { Color = SKColor.Parse("#F3F0F5") }; canvas.DrawRect(Left, y, Right - Left, height, fill); }
            float x = Left;
            for (int i = 0; i < cells.Length; i++)
            {
                float w = Math.Abs(widths[i]) * k; bool right = widths[i] < 0;
                for (int j = 0; j < wrapped[i].Count; j++)
                    Text(canvas, wrapped[i][j], right ? x + w - pad : x + pad, y + 3 + size * (1 + 1.35f * j), size, title ? Grey : i == 0 && head == null ? Grey : Black, bold && !title, right ? SKTextAlign.Right : SKTextAlign.Left);
                x += w;
            }
            y += height;
            using var line = new SKPaint { Color = Pale, StrokeWidth = .6f }; canvas.DrawLine(Left, y, Right, y, line);
        }
        if (head != null) { Need(45); Row(head, true, true); }
        for (int i = 0; i < rows.Count; i++) Row(rows[i], false, strong >= 0 && i >= strong);
        y += 8;
    }

    // Content.
    double Time => data.Final.Time;
    bool Radial => p.Radial;
    string Kindness => p.Imported != null ? "Imported 3D solid" : p.Options.Geometry switch
    {
        GeometryKind.Bar => "Bar (1D)", GeometryKind.Plate => "Plate (2D)", GeometryKind.Block => "Block (3D, layered)",
        GeometryKind.Cylinder => "Cylinder (radial)", _ => "Sphere (radial)"
    };
    // The grid of an imported solid is larger than the solid.
    string Size => p.Imported is { } s ? string.Join(" × ", s.Audit.Size.Select(v => N(v * 1000))) + " mm" : p.SizeText;
    static string Duration(double s) => s switch { < 120 => $"{N(s, "G5")} s", < 7200 => $"{N(s, "G6")} s ({N(s / 60, "F1")} min)", < 172800 => $"{N(s, "G6")} s ({N(s / 3600, "F2")} h)", _ => $"{N(s, "G6")} s ({N(s / 86400, "F2")} days)" };
    void Compose()
    {
        Text(canvas, "HeatSim report", Left, y + 6, 10, Grey); y += 20;
        foreach (var line in Wrap(data.Title, 21, Right - Left)) { Text(canvas, line, Left, y + 18, 21, Black, true); y += 27; }
        Text(canvas, string.Join("  ·  ", new[] { data.Author, data.Date.ToString("d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture) }.Where(s => s != "")), Left, y + 9, 9.5f, Grey);
        y += 26;
        Paragraph(Summary(), 10.5f);
        if (data.Notes.Trim() != "") { Heading("Notes"); Paragraph(data.Notes.Trim()); }
        Heading("Results");
        Table(null, Overview(), [34, 66]); y += 6;
        Field();
        if (!data.Direct && data.Rows.Count > 1) { History(); Evolution(); }
        Probes();
        Balance();
        Setup();
        Warnings();
    }
    string Summary()
    {
        string what = $"{Kindness[..1].ToUpperInvariant()}{Kindness[1..]}, {Size}. ";
        if (data.Direct) return what + $"The steady state was solved directly{(p.Physics?.Instant is double t ? $" for the conditions at {N(t)} s" : "")}. Temperatures lie between {T(data.Coldest.Value)} and {T(data.Hottest.Value)}.";
        string end = data.Final.Steady ? $"reached steady state after {Duration(Time)}" : data.Final.AtEnd ? $"covers {Duration(Time)}, its final time" : $"was stopped at {Duration(Time)}, before it finished";
        return what + $"The simulation started at {T(p.Initial)} and {end}. The highest temperature was {T(data.Hottest.Value)} at {Duration(data.Hottest.Time)}.";
    }
    string Place(Position q) => p.OneDimensional ? $"{(Radial ? "r" : "x")} = {N(q.X)} mm" : p.Nz > 1 || p.Imported != null || p.Options.Geometry == GeometryKind.Block ? $"({N(q.X)}, {N(q.Y)}, {N(q.Z)}) mm" : $"({N(q.X)}, {N(q.Y)}) mm";
    List<string[]> Overview()
    {
        var last = data.Rows[^1];
        var rows = new List<string[]>
        {
            new[] { "Highest temperature", $"{T(data.Hottest.Value)}{(data.Direct ? "" : $" at {Duration(data.Hottest.Time)}")}, {Place(data.Hottest.At)}" },
            new[] { "Lowest temperature", $"{T(data.Coldest.Value)}{(data.Direct ? "" : $" at {Duration(data.Coldest.Time)}")}, {Place(data.Coldest.At)}" }
        };
        if (!data.Direct)
        {
            rows.Add(["Range at the end", $"{T(last.Min)} to {T(last.Max)}"]);
            rows.Add(["Simulated time", Duration(Time) + (data.Final.Steady ? ", steady state reached" : data.Final.AtEnd ? ", final time reached" : ", stopped by the user")]);
            rows.Add(["Time steps", $"{data.Steps:N0} steps, from {N(data.ShortestStep, "G4")} s to {N(data.LongestStep, "G4")} s"]);
        }
        if (data.Stats is { } s) rows.Add(["Calculation time", $"{N(s.Seconds, s.Seconds < 10 ? "F2" : "F0")} s on {ReportData.Machine}"]);
        return rows;
    }

    // One color scale for every picture of the report.
    (double Lo, double Hi) Scale { get { double lo = data.Rows.Min(r => r.Min), hi = data.Rows.Max(r => r.Max); return (lo, Math.Max(lo + 1e-6 + (hi - lo < 1e-6 ? 1 : 0), hi)); } }
    int Layer => data.Layer >= 0 ? Math.Min(data.Layer, p.Nz - 1) : p.Nz / 2;
    void Field()
    {
        var (lo, hi) = Scale;
        if (p.OneDimensional) { Profile(); return; }
        if (p.Imported != null)
        {
            if (data.Picture is { } picture)
            {
                float w = Right - Left, h = Math.Min(300, w * picture.Height / picture.Width); w = h * picture.Width / picture.Height;
                Need(h + 24); canvas.DrawBitmap(picture, new SKRect((Width - w) / 2, y, (Width + w) / 2, y + h)); y += h + 4;
                Caption("View of the solid when the report was made.");
            }
            Sections(); return;
        }
        float space = Right - Left - 62, height = (float)Math.Min(300, space * p.Height / p.Width), width = (float)(height * p.Width / p.Height);
        Need(height + 58);
        float x = Left + 28 + (space - width) / 2;
        Map(new(x, y + 4, x + width, y + 4 + height), data.Final, Layer, true);
        ColorBar(Right - 26, y + 4, height, lo, hi);
        y += height + 28;
        Caption($"Temperature {When(data.Final)}{LayerText(Layer)}. The lines are isotherms every {N((hi - lo) / 12, "G3")} °C and the letters are the probes. Lengths in mm.");
        if (p.Nz > 2)
        {
            int[] layers = [0, p.Nz / 2, p.Nz - 1];
            Row(layers.Select(z => (data.Final, z, LayerText(z)[2..])).ToArray());
            Caption($"Lowest, middle and highest layer {When(data.Final)}.");
        }
    }
    string When(Frame f) => data.Direct ? "at steady state" : $"at {Duration(f.Time)}";
    string LayerText(int z) => p.Options.Geometry == GeometryKind.Block ? $", layer at Z = {N((z + .5) * p.Dz)} mm" : "";
    void Caption(string text) { foreach (var line in Wrap(text, 8.5f, Right - Left)) { Need(12); Text(canvas, line, Width / 2, y + 8, 8.5f, Grey, align: SKTextAlign.Center); y += 12; } y += 8; }
    void Row((Frame Frame, int Layer, string Title)[] items)
    {
        float gap = 12, width = (Right - Left - gap * (items.Length - 1)) / items.Length, height = (float)Math.Min(150, width * p.Height / p.Width);
        float inner = (float)(height * p.Width / p.Height);
        Need(height + 30);
        for (int i = 0; i < items.Length; i++)
        {
            float x = Left + i * (width + gap);
            Text(canvas, items[i].Title, x + width / 2, y + 8, 8, Grey, align: SKTextAlign.Center);
            Map(new(x + (width - inner) / 2, y + 13, x + (width + inner) / 2, y + 13 + height), items[i].Frame, items[i].Layer, false);
        }
        y += height + 20;
    }
    void ColorBar(float x, float top, float height, double lo, double hi)
    {
        for (int i = 0; i < 64; i++) { using var fill = new SKPaint { Color = Inferno.Get(i, 0, 63) }; canvas.DrawRect(x, top + height * (63 - i) / 64, 9, height / 64 + .4f, fill); }
        for (int i = 0; i <= 4; i++) Text(canvas, N(lo + (hi - lo) * i / 4, "G4"), x + 13, top + height * (4 - i) / 4 + (i == 4 ? 7 : i == 0 ? 0 : 3), 7.5f, Grey);
        Text(canvas, "°C", x, top + height + 11, 7.5f, Grey);
    }
    void Map(SKRect area, Frame f, int layer, bool full)
    {
        if (f.Grid is not { } g) return;
        var (lo, hi) = Scale;
        int nx = full ? 900 : 360; double cell = p.Width / nx; int ny = Math.Max(1, (int)Math.Round(p.Height / cell));
        if (ny > nx * 3) { ny = nx * 3; cell = p.Height / ny; nx = Math.Max(1, (int)Math.Round(p.Width / cell)); }
        using var image = new SKBitmap(new SKImageInfo(nx, ny, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        var pixels = new SKColor[nx * ny];
        Parallel.For(0, ny, j =>
        {
            for (int i = 0; i < nx; i++)
                pixels[j * nx + i] = g.Probe(new((i + .5) * p.Width / nx, (j + .5) * p.Height / ny), layer)?.Invoke(f.Temperature) is double t ? Inferno.Get(t, lo, hi) : SKColors.Transparent;
        });
        image.Pixels = pixels;
        using (var still = SKImage.FromBitmap(image)) canvas.DrawImage(still, area, new SKSamplingOptions(SKFilterMode.Linear));
        float k = area.Width / (float)p.Width;
        SKPoint At(double x, double yy) => new(area.Left + k * (float)x, area.Top + k * (float)yy);
        // Isotherms. Each triangle is flat, so its part of a line is straight.
        using (var path = new SKPath())
        using (var pen = new SKPaint { Color = SKColors.White.WithAlpha(170), StrokeWidth = full ? .6f : .4f, Style = SKPaintStyle.Stroke, IsAntialias = true })
        {
            int offset = layer * g.Points.Length;
            foreach (var t in g.Triangles)
            {
                if (g.MaterialAt(t, layer) < 0) continue;
                double a = f.Temperature[offset + t[0]], b = f.Temperature[offset + t[1]], c = f.Temperature[offset + t[2]];
                int Band(double v) => (int)Math.Floor(12 * (v - lo) / (hi - lo));
                for (int n = Math.Max(1, Band(Math.Min(a, Math.Min(b, c))) + 1); n <= Math.Min(11, Band(Math.Max(a, Math.Max(b, c)))); n++)
                {
                    double level = lo + (hi - lo) * n / 12; SKPoint? first = null;
                    for (int j = 0; j < 3; j++)
                    {
                        int u = t[j], v = t[(j + 1) % 3]; double from = f.Temperature[offset + u], to = f.Temperature[offset + v];
                        if ((from < level) == (to < level)) continue;
                        double s = (level - from) / (to - from);
                        var cut = At(1000 * (g.Points[u][0] + s * (g.Points[v][0] - g.Points[u][0])), 1000 * (g.Points[u][1] + s * (g.Points[v][1] - g.Points[u][1])));
                        if (first is { } start) { path.MoveTo(start); path.LineTo(cut); } else first = cut;
                    }
                }
            }
            canvas.DrawPath(path, pen);
        }
        using (var pen = new SKPaint { Color = Black, StrokeWidth = full ? .8f : .5f, Style = SKPaintStyle.Stroke, IsAntialias = true })
            for (int i = -1; i < p.Shapes.Length; i++)
            {
                if (i >= 0 && p.Layered && !p.Shapes[i].Active((layer + .5) * p.Dz)) continue;
                var shape = p.Region(i);
                using var path = new SKPath();
                for (int s = 0; s < shape.Sides().Length; s++) foreach (var q in shape.Curve(s)) { if (path.PointCount == 0) path.MoveTo(At(q.X, q.Y)); else path.LineTo(At(q.X, q.Y)); }
                path.Close(); canvas.DrawPath(path, pen);
            }
        if (!full) return;
        for (int i = 0; i < p.Probes.Length; i++) Marker(At(p.Probes[i].X, p.Probes[i].Y), i);
        using var line = new SKPaint { Color = Grey, StrokeWidth = .6f };
        foreach (double v in Ticks(0, p.Width, 8)) { var q = At(v, p.Height); canvas.DrawLine(q.X, q.Y + 2, q.X, q.Y + 5, line); Text(canvas, N(v, "G5"), q.X, q.Y + 13, 7.5f, Grey, align: SKTextAlign.Center); }
        foreach (double v in Ticks(0, p.Height, 6)) { var q = At(0, v); canvas.DrawLine(q.X - 2, q.Y, q.X - 5, q.Y, line); Text(canvas, N(v, "G5"), q.X - 7, q.Y + 2.6f, 7.5f, Grey, align: SKTextAlign.Right); }
    }
    void Marker(SKPoint at, int i)
    {
        using var fill = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var ring = new SKPaint { Color = SKColor.Parse(p.ProbeColors[i]), Style = SKPaintStyle.Stroke, StrokeWidth = 1.4f, IsAntialias = true };
        canvas.DrawCircle(at, 6, fill); canvas.DrawCircle(at, 6, ring);
        Text(canvas, p.ProbeLetter(i), at.X, at.Y + 2.8f, 8, align: SKTextAlign.Center);
    }
    /// Middle sections of an imported solid in its three directions.
    void Sections()
    {
        var (lo, hi) = Scale; var cells = p.Imported!.Grid.Cells;
        int[] n = [p.Nx, p.Ny, p.Nz], stride = [1, p.Nx, p.Plane];
        float gap = 26, width = (Right - Left - 40 - 2 * gap) / 3, height = 130;
        Need(height + 40);
        for (int axis = 0; axis < 3; axis++)
        {
            int u = axis == 0 ? 1 : 0, v = axis == 2 ? 1 : 2, w = n[u], h = n[v];
            var pixels = new SKColor[w * h];
            for (int j = 0; j < h; j++) for (int i = 0; i < w; i++)
            {
                int c = n[axis] / 2 * stride[axis] + i * stride[u] + j * stride[v];
                // Z points up on the page.
                pixels[(axis == 2 ? j : h - 1 - j) * w + i] = cells[c] < 0 ? SKColors.Transparent : Inferno.Get(data.Final.Temperature[c], lo, hi);
            }
            using var image = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul)) { Pixels = pixels };
            float k = Math.Min(width / w, height / h), x = Left + axis * (width + gap) + (width - k * w) / 2, top = y + 14 + (height - k * h) / 2;
            using var still = SKImage.FromBitmap(image);
            canvas.DrawImage(still, new SKRect(x, top, x + k * w, top + k * h), new SKSamplingOptions(SKFilterMode.Nearest));
            Text(canvas, $"{"XYZ"[axis]} = {N((n[axis] / 2 + .5) * p.Cell)} mm", Left + axis * (width + gap) + width / 2, y + 8, 8, Grey, align: SKTextAlign.Center);
        }
        ColorBar(Right - 26, y + 14, height, lo, hi);
        y += height + 28;
        Caption($"Middle sections {When(data.Final)}.");
    }

    static IEnumerable<double> Ticks(double lo, double hi, int count)
    {
        double raw = (hi - lo) / count, unit = Math.Pow(10, Math.Floor(Math.Log10(raw))), step = unit * (raw / unit) switch { <= 1 => 1, <= 2 => 2, <= 5 => 5, _ => 10 };
        for (double v = Math.Ceiling(lo / step - 1e-9) * step; v <= hi + step * 1e-9; v += step) yield return Math.Abs(v) < step * 1e-9 ? 0 : v;
    }
    /// Line chart. The horizontal axis covers the data without margins.
    void Chart(float height, string across, string up, (string Name, SKColor Color, IReadOnlyList<(double X, double Y)> Points)[] series, double? from = null, double? to = null)
    {
        series = series.Where(s => s.Points.Count > 0).ToArray();
        if (series.Length == 0) return;
        Need(height + 24);
        double x0 = from ?? series.Min(s => s.Points[0].X), x1 = to ?? series.Max(s => s.Points[^1].X), lo = series.Min(s => s.Points.Min(q => q.Y)), hi = series.Max(s => s.Points.Max(q => q.Y));
        if (hi - lo < 1e-9) { lo -= .5; hi += .5; }
        double pad = .06 * (hi - lo); lo -= pad; hi += pad;
        if (x1 <= x0) x1 = x0 + 1;
        float legend = Math.Min(150, series.Max(s => Measure(s.Name, 8.5f)) + 24);
        var area = new SKRect(Left + 42, y + 6, Right - legend - 8, y + height - 24);
        float X(double v) => area.Left + (float)((v - x0) / (x1 - x0)) * area.Width;
        float Y(double v) => area.Bottom - (float)((v - lo) / (hi - lo)) * area.Height;
        using var grid = new SKPaint { Color = Pale, StrokeWidth = .6f };
        using var axis = new SKPaint { Color = Grey, StrokeWidth = .8f };
        foreach (double v in Ticks(lo, hi, 6)) { canvas.DrawLine(area.Left, Y(v), area.Right, Y(v), grid); Text(canvas, N(v, "G5"), area.Left - 5, Y(v) + 3, 8, Grey, align: SKTextAlign.Right); }
        foreach (double v in Ticks(x0, x1, 6)) { canvas.DrawLine(X(v), area.Top, X(v), area.Bottom, grid); Text(canvas, N(v, "G5"), X(v), area.Bottom + 11, 8, Grey, align: SKTextAlign.Center); }
        canvas.DrawLine(area.Left, area.Top, area.Left, area.Bottom, axis); canvas.DrawLine(area.Left, area.Bottom, area.Right, area.Bottom, axis);
        Text(canvas, across, (area.Left + area.Right) / 2, area.Bottom + 22, 8.5f, Grey, align: SKTextAlign.Center);
        canvas.Save(); canvas.RotateDegrees(-90, Left + 8, (area.Top + area.Bottom) / 2);
        Text(canvas, up, Left + 8, (area.Top + area.Bottom) / 2, 8.5f, Grey, align: SKTextAlign.Center); canvas.Restore();
        canvas.Save(); canvas.ClipRect(new(area.Left, area.Top - 1, area.Right + 1, area.Bottom + 1));
        for (int i = 0; i < series.Length; i++)
        {
            using var dash = i % 2 == 1 ? SKPathEffect.CreateDash([5, 3], 0) : null;
            using var pen = new SKPaint { Color = series[i].Color, StrokeWidth = 1.5f, Style = SKPaintStyle.Stroke, IsAntialias = true, PathEffect = dash, StrokeJoin = SKStrokeJoin.Round };
            using var path = new SKPath();
            foreach (var (px, py) in Thin(series[i].Points)) { var q = new SKPoint(X(px), Y(py)); if (path.PointCount == 0) path.MoveTo(q); else path.LineTo(q); }
            canvas.DrawPath(path, pen);
        }
        canvas.Restore();
        for (int i = 0; i < series.Length; i++)
        {
            float line = area.Top + 8 + 14 * i;
            using var dash = i % 2 == 1 ? SKPathEffect.CreateDash([4, 2], 0) : null;
            using var pen = new SKPaint { Color = series[i].Color, StrokeWidth = 1.8f, PathEffect = dash };
            canvas.DrawLine(area.Right + 12, line - 3, area.Right + 26, line - 3, pen);
            string name = series[i].Name; while (name.Length > 1 && Measure(name, 8.5f) > legend - 20) name = name[..^2] + "…";
            Text(canvas, name, area.Right + 30, line, 8.5f);
        }
        y += height + 6;
    }
    // Two thousand points are more than a page can show. Keep the extremes of each stretch.
    static IEnumerable<(double X, double Y)> Thin(IReadOnlyList<(double X, double Y)> points)
    {
        const int limit = 2000;
        if (points.Count <= limit) { foreach (var q in points) yield return q; yield break; }
        yield return points[0];
        int chunk = (int)Math.Ceiling(points.Count / (limit / 2.0));
        for (int i = 1; i < points.Count; i += chunk)
        {
            int lo = i, hi = i;
            for (int j = i; j < Math.Min(points.Count, i + chunk); j++) { if (points[j].Y < points[lo].Y) lo = j; if (points[j].Y > points[hi].Y) hi = j; }
            yield return points[Math.Min(lo, hi)]; if (lo != hi) yield return points[Math.Max(lo, hi)];
        }
        yield return points[^1];
    }
    void Profile()
    {
        double offset = Radial ? p.Options.InnerRadius : 0;
        var centers = Enumerable.Range(0, p.Nx).Select(p.Center).ToArray();
        SKColor[] colors = [SKColor.Parse("#3986AB"), SKColor.Parse("#2E8B6F"), SKColor.Parse("#C57B1E"), Red];
        var frames = data.Direct || data.Moments.Length == 0 ? [data.Final] : data.Moments;
        Chart(210, Radial ? "Radius (mm)" : "Position (mm)", "Temperature (°C)", frames.Select((f, i) =>
            (data.Direct ? "Steady state" : Duration(f.Time).Split(" (")[0], colors[^Math.Min(colors.Length, frames.Length - i)],
            (IReadOnlyList<(double, double)>)centers.Select((q, j) => (q, j)).Where(c => p.Solid(c.q)).Select(c => (c.q.X + offset, f.Temperature[c.j])).ToArray())).ToArray(), offset, offset + p.Width);
        Caption(data.Direct ? "Temperature along the part." : "Temperature along the part at several instants.");
    }
    void History()
    {
        Heading("Temperature against time", 200);
        var series = p.Probes.Select((_, i) => (p.ProbeTitle(i), SKColor.Parse(p.ProbeColors[i]), (IReadOnlyList<(double, double)>)data.Rows.Where(r => double.IsFinite(r.Probes[i])).Select(r => (r.Time, r.Probes[i])).ToArray())).ToArray();
        if (series.Length == 0)
            series = [("Maximum", Red, data.Rows.Select(r => (r.Time, r.Max)).ToArray()), ("Minimum", SKColor.Parse("#3986AB"), data.Rows.Select(r => (r.Time, r.Min)).ToArray())];
        // Use the rest of the page instead of leaving it empty.
        Chart(Math.Clamp(Bottom - y - 34, 165, 230), "Time (s)", "Temperature (°C)", series, 0);
        Caption(p.Probes.Length > 0 ? "Temperature of each probe at every calculated step." : "Highest and lowest temperature of the part at every calculated step.");
    }
    void Evolution()
    {
        if (p.OneDimensional || p.Imported != null || data.Moments.Length < 2) return;
        Heading("Evolution", 190);
        Row(data.Moments.Select(f => (f, Layer, Duration(f.Time).Split(" (")[0])).ToArray());
        Caption($"The temperature field at {data.Moments.Length} instants, with the same colors as above{LayerText(Layer)}.");
    }
    void Probes()
    {
        if (p.Probes.Length == 0) return;
        Heading("Probes");
        var rows = p.Probes.Select((q, i) =>
        {
            var line = data.Rows.Where(r => double.IsFinite(r.Probes[i])).Select(r => (r.Time, T: r.Probes[i])).ToArray();
            if (line.Length == 0) return new[] { p.ProbeTitle(i), Place(q), "outside the part", "", "", "" };
            var top = line.MaxBy(r => r.T); var low = line.MinBy(r => r.T);
            return data.Direct ? new[] { p.ProbeTitle(i), Place(q), N(line[^1].T, "F2") }
                : [p.ProbeTitle(i), Place(q), N(line[0].T, "F2"), N(line[^1].T, "F2"), $"{N(top.T, "F2")} at {N(top.Time, "G4")} s", $"{N(low.T, "F2")} at {N(low.Time, "G4")} s"];
        }).ToArray();
        if (data.Direct) Table(["Probe", "Position", "Temperature [°C]"], rows.Select(r => r[..3]).ToArray(), [30, 40, -30]);
        else Table(["Probe", "Position", "Start [°C]", "End [°C]", "Highest [°C]", "Lowest [°C]"], rows, [24, 24, -12, -12, -19, -19]);
    }
    void Balance()
    {
        var f = data.Final; var energy = data.Energy;
        var ports = data.Largest.Keys.Where(k => k != "Stored").ToArray();
        if (ports.Length == 0) return;
        double peak = ports.Max(k => Math.Abs(data.Largest[k]));
        // Insulated sides carry no heat.
        var used = ports.Where(k => Math.Abs(data.Largest[k]) > 1e-9 * Math.Max(1e-30, peak)).OrderByDescending(k => f.Balance.GetValueOrDefault(k)).ToArray();
        double Rate(string k) => f.Balance.GetValueOrDefault(k);
        double scale = energy.Count == 0 ? 1 : energy.Values.Max(Math.Abs); var (unit, factor) = scale >= 1e7 ? ("MJ", 1e-6) : scale >= 1e4 ? ("kJ", 1e-3) : ("J", 1.0);
        double In(Func<string, double> q) => ports.Sum(k => Math.Max(0, q(k))); double Out(Func<string, double> q) => ports.Sum(k => Math.Min(0, q(k)));
        double E(string k) => energy.GetValueOrDefault(k) * factor;
        string[] Line(string name, string rate, string largest, string joules) => data.Direct ? [name, rate] : [name, rate, largest, joules];
        // A finned part has dozens of sides. Add up those of each shape.
        var groups = used.GroupBy(k => used.Length <= 12 ? k : Side.Replace(p.PortTitle(k), m => m.Value[0] == 'S' ? "Sides of " : "")).Select(g => (Name: g.Count() == 1 ? p.PortTitle(g.First()) : $"{g.Key} ({g.Count()})", Ports: g.ToArray()));
        var rows = groups.Select(g => Line(Capital(g.Name), N(g.Ports.Sum(Rate)), g.Ports.Length == 1 ? N(data.Largest[g.Ports[0]]) : "", N(g.Ports.Sum(E)))).ToList();
        int totals = rows.Count;
        rows.Add(Line("Total entering", N(In(Rate)), "", N(In(E)))); rows.Add(Line("Total leaving", N(Out(Rate)), "", N(Out(E))));
        double stored = f.Balance.GetValueOrDefault("Stored");
        if (!data.Direct) rows.Add(Line("Stored in the part", N(stored), N(data.Largest.GetValueOrDefault("Stored")), N(E("Stored"))));
        double Close(double rest, double size) => Math.Abs(rest) < 1e-9 * size ? 0 : rest;
        rows.Add(Line("Difference", N(Close(In(Rate) + Out(Rate) - stored, Math.Max(1e-30, peak)), "G3"), "", N(Close(In(E) + Out(E) - E("Stored"), Math.Max(1e-30, scale * factor)), "G3")));
        Heading("Heat balance", Math.Min(560, 50 + 17.7f * rows.Count));
        if (data.Direct) Table(["Heat flow, positive into the part", "At steady state [W]"], rows, [70, -30], totals);
        else Table(["Heat flow, positive into the part", "At the end [W]", "Largest [W]", $"Whole run [{unit}]"], rows, [46, -18, -18, -18], totals);
        string depth = !p.OneDimensional && !p.Spherical && p.Imported == null ? $"The values are for a depth of {N(p.ThicknessMm)} mm. " : p.Options.Geometry == GeometryKind.Bar && p.BarAreaMm2 == null ? "The values are for a section of 1 m². " : "";
        Paragraph(depth + (data.Direct ? "" : "The energy adds the heat flow of every step times its length. "), 8.5f, Grey);
    }
    static readonly System.Text.RegularExpressions.Regex Side = new(@"^Side \d+ of |, section \d+$");
    /// "Side 1 of shape 2", "Side 2 of shape 2" and "Side 3 of shape 2" become "sides 1–3 of shape 2".
    static string Join(IEnumerable<string> names)
    {
        var result = new List<string>(); var sides = new Dictionary<string, List<int>>();
        foreach (var name in names)
        {
            var m = System.Text.RegularExpressions.Regex.Match(name, @"^Side (\d+) of (.*)$");
            if (!m.Success || m.Groups[2].Value.Contains("section")) { result.Add(name.ToLowerInvariant()); continue; }
            if (!sides.TryGetValue(m.Groups[2].Value, out var list)) sides[m.Groups[2].Value] = list = [];
            list.Add(int.Parse(m.Groups[1].Value));
        }
        foreach (var (shape, list) in sides)
        {
            list.Sort(); var runs = new List<string>();
            for (int i = 0; i < list.Count;)
            {
                int j = i; while (j + 1 < list.Count && list[j + 1] == list[j] + 1) j++;
                runs.Add(j == i ? $"{list[i]}" : j == i + 1 ? $"{list[i]}, {list[j]}" : $"{list[i]}–{list[j]}"); i = j + 1;
            }
            result.Add($"side{(list.Count > 1 ? "s" : "")} {string.Join(", ", runs)} of {shape}");
        }
        return string.Join("; ", result);
    }
    static string Capital(string s) => s == "" ? s : char.ToUpperInvariant(s[0]) + s[1..];

    void Setup()
    {
        Heading("Model", 130);
        var g = data.Final.Grid;
        var rows = new List<string[]> { new[] { "Geometry", $"{Kindness}, {Size}" } };
        if (!p.OneDimensional && p.Imported == null && !p.Spherical && p.Options.Geometry != GeometryKind.Block) rows.Add(["Depth", $"{N(p.ThicknessMm)} mm"]);
        if (p.Imported is { } solid) rows.Add(["Bodies", string.Join(", ", solid.Audit.Names.Select((n, i) => $"{n} ({p.Spec(solid.File.Bodies[i]).Name})"))]);
        else if (p.Shapes.Length > 0)
        {
            int holes = p.Shapes.Count(s => s.Material == Material.Void);
            rows.Add(["Shapes", $"{p.Shapes.Length}" + (holes > 0 ? $", of which {holes} {(holes == 1 ? "is a hole" : "are holes")}" : "")]);
        }
        rows.Add(["Mesh", g != null ? $"{g.Points.Length:N0} nodes and {g.Triangles.Length:N0} triangles{(p.Nz > 1 ? $" in each of {p.Nz} layers" : "")}, sides from {N(g.Min * 1000, "G3")} to {N(g.Max * 1000, "G3")} mm, smallest angle {N(g.Angle, "F1")}°"
            : $"{data.Nodes:N0} cells of {p.SpacingText}"]);
        rows.Add(["Unknowns", $"{data.Nodes:N0} temperatures"]);
        rows.Add(["Initial temperature", T(p.Initial)]);
        Table(null, rows, [26, 74]);

        Heading("Materials");
        Table(["Material", "k [W/(m K)]", "Density [kg/m³]", "c [J/(kg K)]"], p.Used.Where(m => m != Material.Void).Select(m =>
        {
            var s = p.Spec(m); var own = p.Physics?.Properties?.GetValueOrDefault((int)m); var axes = p.Physics?.Axes?.GetValueOrDefault((int)m);
            string Property(double v, double[][]? table) => table == null ? N(v) : $"{N(table[0][1])} at {N(table[0][0])} °C to {N(table[^1][1])} at {N(table[^1][0])} °C";
            return new[] { s.Name, axes != null ? $"x {N(axes[0])}, y {N(axes[1])}, z {N(axes[2])}" + (own?.K != null ? ", varies with T" : "") : Property(s.Conductivity, own?.K), N(s.Density), Property(s.SpecificHeat, own?.C) };
        }).ToArray(), [34, -26, -18, -22]);
        if (p.Physics?.Contacts?.Where(c => c.Resistance > 0).ToArray() is { Length: > 0 } contacts)
            Table(["Contact between", "Resistance [m² K/W]"], contacts.Select(c => new[] { $"{Body(c.A)} and {Body(c.B)}", N(c.Resistance) }).ToArray(), [70, -30]);

        Heading("Boundary conditions and heat sources", 90);
        Table(["Where", "Condition"], Conditions(), [36, 64]);

        Heading("Calculation", 190);
        var o = p.Options; bool explicitly = o.Scheme == Integrator.Explicit;
        var calc = new List<string[]> { new[] { "Mode", data.Direct ? "Direct steady state" : "Transient" } };
        if (!data.Direct)
        {
            calc.Add(["Integrator", o.Scheme switch { Integrator.Explicit => "Forward Euler (order 1)", Integrator.Implicit => "Backward Euler (order 1)", Integrator.SemiImplicit => "Semi-implicit Euler (order 1)", var s => $"{s} (order {(s == Integrator.BDF2 ? 2 : 3)})" }]);
            calc.Add(["Time step", o.Dt > 0 ? $"Fixed at {N(o.Dt)} s" + (data.LongestStep < o.Dt * .999 ? $", shortened to {N(data.LongestStep, "G4")} s for stability or to meet a change of the conditions" : "") : $"Automatic, {o.Accuracy.ToString().ToLowerInvariant()} accuracy"]);
            calc.Add(["Stops", (o.FinalTime > 0 ? $"At {Duration(o.FinalTime)}" : "At steady state") + (o.SteadyTolerance > 0 ? $"{(o.FinalTime > 0 ? " or at steady state" : "")}, when no temperature changes faster than {N(o.SteadyTolerance)} °C/s" : "")]);
        }
        if (!explicitly || data.Direct) calc.Add(["Linear solver", o.Method == LinearMethod.Automatic ? "Automatic" : o.Method == LinearMethod.CG ? "Conjugate gradient" : o.Method.ToString()]);
        if (p.Physics is { Nonlinear: true } physics) calc.Add(["Nonlinear iteration", $"Tolerance {N(physics.Tolerance)} °C, at most {data.Iterations} of {physics.IterationLimit} iterations in a step"]);
        calc.Add(["Program", $"HeatSim {ReportData.Version}"]);
        calc.Add(["Computer", ReportData.Machine]);
        Table(null, calc, [26, 74]);
    }
    string Body(int i) => p.Imported != null ? p.Imported.Audit.Names[i] : p.Spec((Material)i).Name;
    List<string[]> Conditions()
    {
        static string Curve(Variation v, string unit) => v.Type == VariationKind.Table
            ? $"table from {N(v.Points!.Min(r => r[1]))} to {N(v.Points!.Max(r => r[1]))} {unit} over {N(v.Points![^1][0])} s{(v.Repeat ? ", repeated" : "")}"
            : $"{v.Type.ToString().ToLowerInvariant()}, period {N(v.Period)} s";
        var edges = p.PhysicsEdges();
        string Law(int i)
        {
            var e = edges[i]; var b = p.Physics?.Boundaries.FirstOrDefault(b => b.Index == i); var parts = new List<string>();
            if (e.Type == Kind.Temperature) parts.Add("Fixed temperature, " + (b?.Temperature is { } t ? Curve(t, "°C") : N(e.Value) + " °C"));
            if (e.Type == Kind.Convection) parts.Add($"Convection, h {(b?.Film is { } h ? Curve(h, "W/(m² K)") : N(e.H) + " W/(m² K)")}, air {(b?.Temperature is { } t ? Curve(t, "°C") : N(e.Value) + " °C")}");
            if (b?.Emissivity > 0) parts.Add($"Radiation, emissivity {N(b.Emissivity)}, surroundings {(b.Surroundings is { } s ? Curve(s, "°C") : N(b.Environment) + " °C")}");
            string unit = e.Total ? "W" : "W/m²";
            if (e.Type != Kind.Temperature && (b?.Flux != null || e.Heat != 0)) parts.Add("Applied heat, " + (b?.Flux is { } q ? Curve(q, unit) : $"{N(e.Heat)} {unit}"));
            return parts.Count == 0 ? "Insulated" : string.Join(". ", parts);
        }
        var keys = p.UsesCells ? [] : Enumerable.Range(-1, p.Shapes.Length + 1).SelectMany(p.Keys).ToArray();
        // Sides between two materials are inside the part.
        bool Exposed(int i) => i >= keys.Length || data.Final.Grid is not { } g || g.Area(keys[i], p) > 0;
        string Name(int i) => p.Imported != null ? p.PortTitle($"Zone({i + 1})") : p.OneDimensional ? p.PortTitle($"End({i})") : i < keys.Length ? p.PortTitle($"Side({i})") : p.PortTitle($"Face({i - keys.Length})");
        bool Skip(int i) => p.Radial && i == 0 && p.Options.InnerRadius == 0 || !p.UsesCells && (p.Options.Geometry is GeometryKind.Cylinder or GeometryKind.Sphere) && i >= keys.Length;
        var rows = Enumerable.Range(0, edges.Length).Where(i => !Skip(i) && Exposed(i)).GroupBy(Law).Select(g =>
        {
            return new[] { Capital(Join(g.Select(Name))), g.Key };
        }).ToList();
        foreach (var s in p.Sources)
        {
            string unit = s.Total || s.A != null && s.B == null ? "W" : s.A != null ? "W/m" : "W/m³";
            string where = s.A is { } a ? s.B is { } b ? $"Line {Place(a)} to {Place(b)}" : $"Point {Place(a)}" : s.Region < 0 ? "Whole part" : $"Shape {s.Region + 1}";
            rows.Add([where, "Heat source, " + (s.Variation is { } v ? v.Type == VariationKind.Table ? Curve(v, unit) : $"{N(s.Power)} {unit}, {Curve(v, unit)}" : $"{N(s.Power)} {unit}")]);
        }
        if (p.Imported is { } solid) for (int i = 0; i < solid.File.WattsPerM3.Length; i++)
            if (solid.File.WattsPerM3[i] != 0 || p.Physics?.Generation?.ContainsKey(i) == true)
                rows.Add([solid.Audit.Names[i], "Internal heat, " + (p.Physics?.Generation?.GetValueOrDefault(i) is { } v ? Curve(v, "W/m³") : $"{N(solid.File.WattsPerM3[i])} W/m³")]);
        for (int i = 0; i < p.Points.Length; i++)
            rows.Add([$"Fixed point {Place(p.Points[i].Position)}", p.Physics?.Fixed?.GetValueOrDefault(i) is { } v ? Curve(v, "°C") : N(p.Points[i].Temperature) + " °C"]);
        return rows;
    }
    void Warnings()
    {
        var list = new List<string>();
        if (data.OutsideRange) list.Add("Some temperatures left the range of a property table or the physical range. The nearest value of the table was used.");
        if (data.Final.Grid?.Unbounded == true) list.Add("The part receives power and has no way to release it, so it never settles.");
        if (p.Physics?.Boundaries.Any(b => b.Emissivity > 0) == true) list.Add("Radiation assumes large surroundings at one temperature. Heat exchanged between surfaces of the part, for example inside cavities or between fins, is not included.");
        if (!data.Direct && !data.Final.Finished) list.Add("The run had not finished when the report was made.");
        if (list.Count == 0) return;
        Heading("Limits of this result");
        foreach (var text in list) Paragraph("•  " + text);
    }
}
