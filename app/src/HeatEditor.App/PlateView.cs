using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Platform;
using SkiaSharp;

namespace HeatEditor.App;

// Record the UI state on the UI thread. The compositor only replays immutable pictures.
sealed class Picture(Rect bounds, SKPicture picture) : ICustomDrawOperation
{
    public Rect Bounds => bounds;
    public void Dispose() => picture.Dispose();
    public bool Equals(ICustomDrawOperation? other) => false;
    public bool HitTest(Point p) => Bounds.Contains(p);
    public void Render(ImmediateDrawingContext context)
    {
        using var lease = context.TryGetFeature<ISkiaSharpApiLeaseFeature>()?.Lease();
        lease?.SkCanvas.DrawPicture(picture);
    }
}

sealed partial class PlateView : Panel
{
    sealed class Surface(PlateView parent) : Control { public override void Render(DrawingContext context) => parent.Paint(context); }
    readonly Surface surface;
    public void Repaint() => surface.InvalidateVisual();
    readonly EditorViewModel vm;
    readonly TextBlock hover;
    readonly Plate p;
    Rect area;
    double zoom;
    /// Without the tools at its left the part goes in the middle.
    public bool Centered;
    Shape? preview;
    int target = -1, probe = -1;
    bool resize;
    Position start;
    public static string Swatch(Plate plate,Material m) => m==Material.Void?"#00000000":plate.Spec(m).Color;
    public PlateView(EditorViewModel model, TextBlock info)
    {
        vm = model; hover = info; p = vm.Model;
        Named(this, L("canvas"));
        if (vm.PlacingPoint || vm.PlacingProbe) Cursor = new Cursor(StandardCursorType.Cross);
        surface = new Surface(this) { IsHitTestVisible = false }; Children.Add(surface);
        Background = Brushes.Transparent; ClipToBounds = true;
        for (int i = 0; i < (p.OneDimensional ? 2 : 0); i++)
        {
            int side = i;
            var edge = p.Edges[i];
            if (p.Radial && i == 0 && p.Options.InnerRadius == 0) edge = new Edge();
            string text = edge.Type == Kind.Insulated ? L("insulated") : (edge.Type == Kind.Convection ? L("air") + " " : "") + edge.Value + " °C";
            var row = Row();
            row.Children.Add(new Border { Background = EdgeColor(edge), Width = 9, Height = 9, CornerRadius = new(5) });
            var label = Label(text, 13, true);
            label.Foreground = vm.Selection == -2 - i ? Bg : Fg;
            row.Children.Add(label);
            var b = Btn(L(new[] { "left", "right", "top", "bottom" }[i]) + ": " + text, () => vm.Select(-2 - side), row);
            if (p.Radial && i == 0 && p.Options.InnerRadius == 0) b.IsEnabled = false;
            b.Background = vm.Selection == -2 - i ? Fg : PanelColor; b.Padding = new(10, 6); b.CornerRadius = new(18);
            Children.Add(b);
        }
    }
    SolidColorBrush EdgeColor(Edge e) => e.Type == Kind.Insulated ? Soft : new(Color.Parse(Inferno.Get(e.Value, vm.Range.Min, vm.Range.Max).ToString()));

    protected override Size MeasureOverride(Size available)
    {
        foreach (var c in Children) c.Measure(available);
        return new Size(0, 0);
    }
    protected override Size ArrangeOverride(Size size)
    {
        zoom = vm.Magnification * Math.Max(.001, Math.Min((size.Width - 230) / p.Width, (size.Height - 110) / p.Height));
        double w = p.Width * zoom, h = p.Height * zoom;
        area = new(vm.Pan.X + (size.Width - w + (Centered ? 0 : 76)) / 2, vm.Pan.Y + (size.Height - h - 12) / 2, w, h);
        Point[] centres = [new(area.Left,area.Center.Y),new(area.Right,area.Center.Y),
            new(area.Center.X,area.Top),new(area.Center.X,area.Bottom)];
        for (int i = 0; i < (p.OneDimensional ? 2 : 0); i++)
        {
            var c = Children[i + 1]; var s = c.DesiredSize;
            c.Arrange(new Rect(centres[i].X - s.Width / 2, centres[i].Y - s.Height / 2, s.Width, s.Height));
        }
        surface.Arrange(new Rect(size));
        return size;
    }
    Position Local(Point q) => new((q.X - area.X) / zoom, (q.Y - area.Y) / zoom);
    SKPoint Pixel(double x, double y) => new((float)(area.X + zoom * x), (float)(area.Y + zoom * y));
    SKPoint Handle(Shape s) => s.Circle ? Pixel(s.X + s.W / Math.Sqrt(2), s.Y + s.W / Math.Sqrt(2)) : Pixel(s.X + s.W, s.Y + s.H);
    static SKColor C(SolidColorBrush brush) => new SKColor(brush.Color.R, brush.Color.G, brush.Color.B, brush.Color.A);
    static void Draw(SKCanvas c, Shape s, SKPaint paint)
    {
        if (s.Circle) c.DrawCircle((float)s.X, (float)s.Y, (float)s.W, paint);
        else if (s.Path != null) { using var path = ShapePath(s); c.DrawPath(path, paint); }
        else c.DrawRect((float)s.X, (float)s.Y, (float)s.W, (float)s.H, paint);
    }
    void Paint(DrawingContext context)
    {
        if (zoom <= 0) return;
        using var recorder = new SKPictureRecorder();
        var c = recorder.BeginRecording(new(0, 0, (float)Bounds.Width, (float)Bounds.Height));
        using var pen = new SKPaint { IsAntialias = true, Color = C(Ink("#D5CFDA", "#30283A")) };
        for (int y = 10; y < Bounds.Height; y += 22) for (int x = 10; x < Bounds.Width; x += 22) c.DrawCircle(x, y, 1.15f, pen);
        c.Save();
        c.Translate((float)area.X, (float)area.Y);
        c.Scale((float)zoom);
        var rect = new SKRect(0, 0, (float)p.Width, (float)p.Height);
        if (p.Outline is { } outline && !p.OneDimensional) { using var path = ShapePath(outline); c.ClipPath(path, SKClipOperation.Intersect, true); }
        else c.ClipRect(rect);
        c.SaveLayer();
        var shapes = preview == null ? p.Shapes : EditorViewModel.Replace(p.Shapes, target, preview);
        using var fill = new SKPaint { IsAntialias = true };
        void MaterialFill(Material m)
        {
            var end = m switch { Material.Steel => "#8d8a95", Material.Custom => "#40847e", Material.Copper => "#c4703f", _ => "#bfc3cf" };
            using var shader = SKShader.CreateLinearGradient(new(0, 0), new(rect.Width / 2, rect.Height),
                [SKColor.Parse(Swatch(p,m)), SKColor.Parse((int)m>=5?Swatch(p,m):end)], null, SKShaderTileMode.Clamp);
            fill.Shader = shader;
            fill.BlendMode = m == Material.Void ? SKBlendMode.Clear : SKBlendMode.SrcOver;
        }
        MaterialFill(p.Base); c.DrawPaint(fill);
        foreach (var s in shapes) { if (p.Layered && !s.Active(vm.SliceZ)) continue; MaterialFill(s.Material); Draw(c, s, fill); }
        if (vm.Thermal && preview == null)
        {
            if (p.OneDimensional)
            {
                c.Clear(SKColors.Transparent);
                using var mask = new SKPaint { Color = SKColors.White };
                for (int j = 0; j < p.Nx; j++) if (p.Solid(p.Center(j))) c.DrawRect((float)(j * p.Dx), 0, (float)p.Dx, rect.Height, mask);
            }
            if (p.OneDimensional) PaintHeat(c, rect);
            else if (vm.Frame?.Grid is { } gridData) PaintTriangles(c, gridData, vm.Frame.Temperature);
        }
        if (p.Options.Grid && !p.OneDimensional && vm.Triangulation is { } mesh) DrawGrid(c, mesh);
        if (p.Options.Grid && p.OneDimensional && p.Dx * zoom >= 3)
        {
            using var grid = new SKPaint { Color = SKColors.White.WithAlpha(100), StrokeWidth = (float)(.8 / zoom), BlendMode = SKBlendMode.SrcATop };
            for (int j = 1; j < p.Nx; j++) c.DrawLine((float)(j * p.Dx), 0, (float)(j * p.Dx), rect.Height, grid);
            for (int j = 1; j < p.Ny; j++) c.DrawLine(0, (float)(j * p.Dy), rect.Width, (float)(j * p.Dy), grid);
        }
        c.Restore();
        pen.Style = SKPaintStyle.Stroke;
        for (int i = 0; i < shapes.Length && !(p.OneDimensional && vm.Thermal); i++)
        {
            if (p.Layered && !shapes[i].Active(vm.SliceZ)) continue;
            bool active = i == (preview == null ? vm.Selection : target);
            pen.Color = active ? C(Accent) : vm.Thermal ? SKColors.White.WithAlpha(115) : C(Soft);
            pen.StrokeWidth = (float)((active ? 2.5 : 1.2) / zoom);
            Draw(c, shapes[i], pen);
        }
        c.Restore();
        pen.Style = SKPaintStyle.Fill;
        for (int i = 0; i < (p.OneDimensional ? 2 : 0); i++)
        {
            var edge = p.Radial && i == 0 && p.Options.InnerRadius == 0 ? new Edge() : p.Edges[i]; pen.Color = C(EdgeColor(edge));
            if (edge.Type == Kind.Insulated) pen.Color = pen.Color.WithAlpha(95);
            var a = Bar(i);
            c.DrawRoundRect(new SKRect((float)a.Left, (float)a.Top, (float)a.Right, (float)a.Bottom), 4, 4, pen);
        }
        if (p.OneDimensional && !vm.Thermal) { pen.Color = C(Accent); pen.StrokeWidth = 2; c.DrawLine(Pixel(0, p.Height / 2), Pixel(p.Width, p.Height / 2), pen); }
        if (!p.OneDimensional) DrawSides(c);
        int selected = preview == null ? vm.Selection : target;
        if (selected >= 0 && shapes[selected].Path == null)
        {
            var h = Handle(shapes[selected]);
            pen.Color = C(Accent); c.DrawCircle(h, 9, pen); pen.Color = C(PanelColor); c.DrawCircle(h, 6, pen);
        }
        if (vm.Thermal && preview == null) PaintProbes(c);
        if (p.Points.Length > 0)
        {
            using var font = new SKFont(Face, 13);
            for (int j = 0; j < p.Points.Length; j++)
            {
                var point = p.Points[j];
                if (p.Slice(point.Position.Z) != vm.SliceIndex || !p.Solid(point.Position)) continue;
                var center = Pixel(point.Position.X, point.Position.Y);
                pen.Color = C(PanelColor); c.DrawCircle(center, 9, pen);
                pen.Color = C(Accent); c.DrawCircle(center, 6, pen);
                if (vm.PointIndex != j) continue;
                var text = $"{point.Temperature} °C";
                float width = font.MeasureText(text, pen) + 18;
                float x = Math.Clamp(center.X - width / 2, 0, (float)Bounds.Width - width);
                float y = center.Y - 38;
                pen.Color = C(PanelColor); c.DrawRoundRect(new SKRect(x, y, x + width, y + 24), 9, 9, pen);
                pen.Color = C(Fg); c.DrawText(text, x + 9, y + 17, SKTextAlign.Left, font, pen);
            }
        }
        context.Custom(new Picture(new Rect(Bounds.Size), recorder.EndRecording()));
    }
    partial void PaintHeat(SKCanvas c, SKRect rect);
    partial void PaintProbes(SKCanvas c);
    partial void ProbeDrag(Position q, bool finish);
    partial void Readout(Position q, ref string text);
    Rect Bar(int i) => i < 2 ? new(i == 0 ? area.Left - 12 : area.Right + 5, area.Top, 7, area.Height)
        : new(area.Left, i == 2 ? area.Top - 12 : area.Bottom + 5, area.Width, 7);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed) { panStart = e.GetPosition(this); e.Pointer.Capture(this); e.Handled = true; return; }
        if (e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var pt = e.GetPosition(this);
        if (Children.Skip(1).Any(b => b.Bounds.Contains(pt))) return;
        for (int i = 0; i < (p.OneDimensional ? 2 : 0); i++) if (Bar(i).Inflate(2).Contains(pt)) { vm.Select(-2 - i); return; }
        bool Near(SKPoint a, double r) => Math.Pow(a.X - pt.X, 2) + Math.Pow(a.Y - pt.Y, 2) <= r * r;
        start = Local(pt) with { Z = vm.SliceZ };
        if (vm.Drawing != null)
        {
            if (vm.Draft.Count >= 3 && Near(Pixel(vm.Draft[0].X, vm.Draft[0].Y), 10)) vm.DrawKey(Key.Enter);
            else if (area.Contains(pt)) vm.DrawPoint(Snapped(start));
            e.Handled = true; return;
        }
        if (vm.PlacingProbe)
        {
            e.Handled = true;
            if (area.Contains(pt) && !vm.AddProbe(start)) hover.Text = L("pointVoid");
            return;
        }
        if (vm.PlacingPoint)
        {
            e.Handled = true;
            if (area.Contains(pt) && !vm.PlacePoint(start)) hover.Text = L("pointVoid");
            return;
        }
        int point = Array.FindLastIndex(p.Points, q => p.Slice(q.Position.Z) == vm.SliceIndex && p.Solid(q.Position) && Near(Pixel(q.Position.X, q.Position.Y), 9));
        if (point >= 0) { vm.Select(-8 - point); return; }
        if (!p.OneDimensional && !vm.Thermal && StartVertex(pt, e)) return;
        resize = vm.Selection >= 0 && p.Shapes[vm.Selection].Path == null && Near(Handle(p.Shapes[vm.Selection]), 12);
        if (!resize && vm.Thermal) probe = Array.FindIndex(p.Probes, q => p.Slice(q.Z) == vm.SliceIndex && Near(Pixel(q.X, q.Y), 18));
        if (probe < 0 && !resize && !p.OneDimensional && SideAt(pt) is { } key)
        {
            vm.PickSide(key, (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift)) != 0); return;
        }
        if (probe < 0)
        {
            target = resize ? vm.Selection : area.Contains(pt) ? p.Hit(start.X, start.Y,vm.SliceZ) : -1;
            if (target < 0) { vm.Select(-1); return; }
        }
        e.Pointer.Capture(this); e.Handled = true;
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var pt = e.GetPosition(this);
        var q = Local(pt) with { Z = vm.SliceZ };
        if (panStart is { } origin) { vm.Pan += pt - origin; panStart = pt; InvalidateArrange(); Repaint(); return; }
        if (vertex >= 0) { moveTo = Snapped(q); Repaint(); return; }
        string text = "";
        if (area.Contains(pt))
        {
            text = $"{q.X:F1}, {q.Y:F1} mm   ·   " + EditorWindow.MaterialName(p, p.At(q.X, q.Y,vm.SliceZ));
            Readout(q, ref text);
        }
        hot = p.OneDimensional ? null : SideAt(pt);
        if (hot is { } k) text = $"{L("side")} {k.Index + 1}.{k.Part + 1} · {EditorWindow.Description(p.Get(k))}";
        hover.Text = text; Repaint();
        if (e.Pointer.Captured != this || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (probe >= 0) { ProbeDrag(q, false); return; }
        if (target < 0) return;
        var s = p.Shapes[target];
        double Snap(double x, double min, double max) => Math.Clamp(p.Snap > 0 ? Math.Round(x / p.Snap) * p.Snap : x, min, max);
        var candidate = resize ? s.Circle ? s with { W = Snap(Math.Sqrt(Math.Pow(q.X - s.X, 2) + Math.Pow(q.Y - s.Y, 2)), 1, Math.Min(p.Width, p.Height)) }
            : s with { W = Snap(q.X - s.X, 1, p.Width), H = Snap(q.Y - s.Y, 1, p.Height) }
            : s with { X = Snap(s.X + q.X - start.X, 0, p.Width - (s.Circle ? 0 : 1)), Y = Snap(s.Y + q.Y - start.Y, 0, p.Height - (s.Circle ? 0 : 1)) };
        preview = candidate == s ? null : candidate;
        Repaint();
    }
    protected override void OnPointerExited(PointerEventArgs e) => hover.Text = "";
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (e.Pointer.Captured != this) return;
        if (panStart != null) { panStart = null; e.Pointer.Capture(null); return; }
        if (vertex >= 0) { FinishVertex(e); return; }
        if (probe >= 0) ProbeDrag(Local(e.GetPosition(this)), true);
        else if (target >= 0)
        {
            if (preview != null) { vm.Thermal = false; vm.Edit(p with { Shapes = EditorViewModel.Replace(p.Shapes, target, preview) }, target); }
            else vm.Select(target);
        }
        e.Pointer.Capture(null);
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        panStart = null; vertex = -1; target = probe = -1; preview = null; Repaint();
    }
}
