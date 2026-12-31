using SkiaSharp;

namespace HeatEditor.App;

sealed partial class PlateView
{
    Point? panStart;
    static SKPoint Scale(SKPoint a, double f) => new((float)(a.X * f), (float)(a.Y * f));
    SideKey? hot;
    int vertex = -1;
    bool bending;
    Position? moveTo;
    Position Snapped(Position q) => p.Snap <= 0 ? q : new(Math.Clamp(Math.Round(q.X / p.Snap) * p.Snap, 0, p.Width), Math.Clamp(Math.Round(q.Y / p.Snap) * p.Snap, 0, p.Height), q.Z);
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var cursor = e.GetPosition(this);
        double next = Math.Clamp(vm.Magnification * Math.Pow(1.15, e.Delta.Y), .25, 32);
        vm.Pan += (cursor - area.Center) * (1 - next / vm.Magnification);
        vm.Magnification = next; InvalidateArrange(); Repaint(); e.Handled = true;
    }
    static SKPath ShapePath(Shape shape)
    {
        var path = new SKPath();
        if (shape.Circle) path.AddCircle((float)shape.X, (float)shape.Y, (float)shape.W);
        else
        {
            var a = shape.Along(0, 0); path.MoveTo((float)a.X, (float)a.Y);
            for (int i = 0; i < shape.Sides().Length; i++)
                foreach (var q in shape.Curve(i)) path.LineTo((float)q.X, (float)q.Y);
            path.Close();
        }
        return path;
    }
    IEnumerable<(SideKey key, SKPoint[] curve)> Curves()
    {
        for (int i = p.Shapes.Length - 1; i >= -1; i--)
        {
            if (i>=0 && p.Layered && !p.Shapes[i].Active(vm.SliceZ)) continue;
            var s = p.Region(i); var sides = p.Boundary(i);
            foreach (var k in p.Keys(i))
            {
                var parts = sides[k.Index].Parts;
                var curve = s.Curve(k.Index, parts[k.Part].Start, parts.ElementAtOrDefault(k.Part + 1)?.Start ?? 1).Select(a => Pixel(a.X, a.Y)).ToArray();
                yield return (k, curve);
            }
        }
    }
    SideKey? SideAt(Point point)
    {
        double best = 9 * 9; SideKey? hit = null;
        foreach (var (key, curve) in Curves())
        {
            for (int i = 1; i < curve.Length; i++)
            {
                var a = curve[i - 1]; var b = curve[i];
                double dx = b.X - a.X, dy = b.Y - a.Y, x = point.X - a.X, y = point.Y - a.Y;
                double t = Math.Clamp((dx * x + dy * y) / Math.Max(1e-14, dx * dx + dy * dy), 0, 1);
                double d = Math.Pow(x - t * dx, 2) + Math.Pow(y - t * dy, 2);
                if (d < best) { best = d; hit = key; }
            }
        }
        return hit;
    }
    bool StartVertex(Point pt, PointerPressedEventArgs e)
    {
        if (vm.Selection < -1) return false;
        var s = p.Region(vm.Selection);
        if (s.Circle) return false;
        foreach (var k in vm.Sides)
        {
            foreach (bool mid in new[] { false, true })
            {
                var q = s.Along(k.Index, mid ? .5 : 0); var a = Pixel(q.X, q.Y);
                if (Math.Pow(a.X - pt.X, 2) + Math.Pow(a.Y - pt.Y, 2) > 64) continue;
                vertex = k.Index; bending = mid; moveTo = null; e.Pointer.Capture(this); e.Handled = true; return true;
            }
        }
        return false;
    }
    void FinishVertex(PointerReleasedEventArgs e)
    {
        int i = vertex; var dest = moveTo; e.Pointer.Capture(null); vertex = -1; moveTo = null;
        if (dest is not { } q) return;
        var s = p.Region(vm.Selection); var path = p.Boundary(vm.Selection); var side = path[i];
        if (bending)
        {
            var a = s.Along(i, 0); var b = s.Along(i, 1);
            double x = b.X - a.X, y = b.Y - a.Y;
            double bulge = 2 * (y * (q.X - a.X) - x * (q.Y - a.Y)) / (x * x + y * y);
            side = side with { Sweep = 4 * Math.Atan(bulge) * 180 / Math.PI };
        }
        else side = side with { Start = new(q.X - s.X, q.Y - s.Y) };
        vm.SetPath(vm.Selection, EditorViewModel.Replace(path, i, side));
    }
    void DrawSides(SKCanvas c)
    {
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke };
        using var font = new SKFont(Face, 12);
        using var ink = new SKPaint { IsAntialias = true, Color = C(Fg) };
        using var insulated=SKPathEffect.CreateDash([5,4],0);
        using var convection=SKPathEffect.CreateDash([9,3,2,3],0);
        foreach (var (k, curve) in Curves())
        {
            bool selected = vm.Sides.Contains(k);
            var e = p.Get(k);
            bool active = vm.Triangulation == null || vm.Triangulation.Area(k, p) > 0;
            if (!active && !selected && hot != k) continue;
            paint.Color = selected || hot == k ? C(Accent) : e.Type switch { Kind.Convection => SKColor.Parse("#2EAFA3"), Kind.Temperature => SKColor.Parse("#EE785B"), _ => C(Soft) };
            paint.StrokeWidth = selected || hot == k ? 4 : 2;
            paint.PathEffect=e.Type switch { Kind.Insulated=>insulated, Kind.Convection=>convection, _=>null };
            c.DrawPoints(SKPointMode.Polygon, curve, paint);
            paint.PathEffect = null;
            var a = curve[0]; var b = curve[^1];
            if (!vm.Thermal && Math.Abs(a.X - b.X) > 110 && Math.Abs(a.Y - b.Y) < 1)
                c.DrawText(EditorWindow.Description(e), (a.X + b.X) / 2, a.Y - 7, SKTextAlign.Center, font, ink);
            if (!vm.Thermal && selected && !p.Region(k.Shape).Circle)
            {
                var shape = p.Region(k.Shape);
                foreach (var t in new[] { 0.0, .5 })
                {
                    var q = shape.Along(k.Index, t);
                    c.DrawCircle(Pixel(q.X, q.Y), t == 0 ? 6 : 4, paint);
                }
            }
        }
        paint.Color = C(Accent); paint.StrokeWidth = 3;
        if (moveTo is { } dest) c.DrawCircle(Pixel(dest.X, dest.Y), 7, paint);
        foreach (var l in p.Sources)
        {
            if (l.A is not { } a) continue;
            if (l.B is { } b) c.DrawLine(Pixel(a.X, a.Y), Pixel(b.X, b.Y), paint);
            c.DrawCircle(Pixel(a.X, a.Y), 5, paint);
        }
        var draft = vm.Draft.Select(q => Pixel(q.X, q.Y)).ToArray();
        if (draft.Length > 1) c.DrawPoints(SKPointMode.Polygon, draft, paint);
        foreach (var q in draft) c.DrawCircle(q, 4, paint);
    }
    static SKPoint[] Points(GridData g) => g.Points.Select(a => new SKPoint((float)(a[0] * 1000), (float)(a[1] * 1000))).ToArray();
    void DrawGrid(SKCanvas c, GridData m)
    {
        using var pen = new SKPaint { Color = C(Soft).WithAlpha(140), StrokeWidth = (float)(.65 / zoom) };
        var q = Points(m);
        foreach (var f in m.Triangles) if (m.MaterialAt(f,vm.SliceIndex)>=0) for (int j = 0; j < 3; j++) c.DrawLine(q[f[j]], q[f[(j + 1) % 3]], pen);
    }
    void PaintTriangles(SKCanvas c, GridData g, double[] values)
    {
        var q = Points(g); var (lo, hi) = vm.Range;
        int offset = vm.SliceIndex * q.Length;
        var flux = vm.Flux ? new SKPoint[g.Triangles.Length] : Array.Empty<SKPoint>(); double peak = 1e-12;
        if (vm.Flux) for (int i = 0; i < flux.Length; i++)
        {
            var f = g.Triangles[i]; if (g.MaterialAt(f,vm.SliceIndex)<0) continue; var u = q[f[1]] - q[f[0]]; var v = q[f[2]] - q[f[0]];
            double a = values[offset + f[1]] - values[offset + f[0]], b = values[offset + f[2]] - values[offset + f[0]];
            double mean = (values[offset + f[0]] + values[offset + f[1]] + values[offset + f[2]]) / 3, factor = -1000 / (u.X * v.Y - u.Y * v.X);
            var material = (Material)g.MaterialAt(f,vm.SliceIndex);
            flux[i] = new((float)(factor * p.Conductivity(material, 0, mean) * (a * v.Y - b * u.Y)), (float)(factor * p.Conductivity(material, 1, mean) * (b * u.X - a * v.X)));
            peak = Math.Max(peak, flux[i].Length);
        }
        using var fill = new SKPaint { BlendMode = SKBlendMode.SrcOver };
        using var pen = new SKPaint { Color = SKColors.White.WithAlpha(175), IsAntialias = true, StrokeWidth = (float)(1 / zoom) };
        // Batch vertices below the 16-bit index limit and interpolate node
        // colours in each triangle. Isotherms use the actual linear field.
        for (int first = 0; first < g.Triangles.Length; first += 16000)
        {
            int count = Math.Min(16000, g.Triangles.Length - first);
            var vertices = new SKPoint[count * 3]; var colors = new SKColor[vertices.Length];
            for (int i = 0; i < count; i++)
            {
                var f = g.Triangles[first + i];
                if (g.MaterialAt(f,vm.SliceIndex)<0) continue;
                for (int j = 0; j < 3; j++)
                {
                    vertices[3 * i + j] = q[f[j]];
                    colors[3 * i + j] = vm.Flux ? Inferno.Get(flux[first + i].Length, 0, peak) : Inferno.Get(values[offset + f[j]], lo, hi);
                }
            }
            using var batch = SKVertices.CreateCopy(SKVertexMode.Triangles, vertices, null, colors);
            c.DrawVertices(batch, SKBlendMode.Dst, fill);
        }
        if (vm.Flux)
        {
            var occupied = new HashSet<(int, int)>();
            for (int i = 0; i < flux.Length; i++)
            {
                var f = g.Triangles[i]; var a = q[f[0]]; var b = q[f[1]]; var d = q[f[2]];
                var mid = new SKPoint((a.X + b.X + d.X) / 3, (a.Y + b.Y + d.Y) / 3);
                if (flux[i].Length < peak * 1e-5 || !occupied.Add(((int)(mid.X * zoom / 30), (int)(mid.Y * zoom / 30)))) continue;
                var u = flux[i].X / flux[i].Length; var v = flux[i].Y / flux[i].Length;
                var tip = mid + Scale(new(u, v), 10 / zoom);
                c.DrawLine(mid, tip, pen);
                foreach (int dir in new[] { -1, 1 }) c.DrawLine(tip, tip + Scale(new(-u + dir * v, -v - dir * u), 3 / zoom), pen);
            }
            using var font = new SKFont(Face, (float)(13 / zoom));
            c.DrawText($"0 – {peak:G4} W/m²", (float)(8 / zoom), (float)(19 / zoom), SKTextAlign.Left, font, pen);
            return;
        }
        if (!vm.Contours) return;
        foreach (var f in g.Triangles)
        {
            if (g.MaterialAt(f,vm.SliceIndex)<0) continue;
            double a0 = values[offset+f[0]], a1 = values[offset+f[1]], a2 = values[offset+f[2]];
            int Band(double t) => (int)Math.Floor(12 * (t-lo) / (hi-lo));
            int firstBand = Math.Max(1, Band(Math.Min(a0,Math.Min(a1,a2)))+1);
            int lastBand = Math.Min(11, Band(Math.Max(a0,Math.Max(a1,a2))));
            for (int k = firstBand; k <= lastBand; k++)
            {
                double level = lo + (hi - lo) * k / 12; SKPoint? first = null;
                for (int j = 0; j < 3; j++)
                {
                    int a = f[j], b = f[(j + 1) % 3]; double x = values[offset + a], y = values[offset + b];
                    if ((x < level) == (y < level)) continue;
                    var cut = q[a] + Scale(q[b] - q[a], (level - x) / (y - x));
                    if (first is { } hit) c.DrawLine(hit, cut, pen); else first = cut;
                }
            }
        }
    }
}
