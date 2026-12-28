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
    Shape? preview;
    int target = -1, probe = -1;
    bool resize;
    Position start;
    public static string Swatch(Material m) => m switch { Material.Steel => "#a9a6b0", Material.Copper => "#e39a72", Material.Custom => "#87c8be", Material.Aluminum => "#dfe1e8", _ => "#00000000" };
    public PlateView(EditorViewModel model, TextBlock info)
    {
        vm = model; hover = info; p = vm.Model;
        Named(this, L("canvas"));
        surface = new Surface(this) { IsHitTestVisible = false }; Children.Add(surface);
        Background = Brushes.Transparent; ClipToBounds = true;
        for (int i = 0; i < 4; i++)
        {
            int side = i;
            var edge = p.Edges[i];
            string text = edge.Type == Kind.Insulated ? L("insulated") : (edge.Type == Kind.Convection ? L("air") + " " : "") + edge.Value + " °C";
            var row = Row();
            row.Children.Add(new Border { Background = EdgeColor(edge), Width = 9, Height = 9, CornerRadius = new(5) });
            var label = Label(text, 13, true);
            label.Foreground = vm.Selection == -2 - i ? Bg : Fg;
            row.Children.Add(label);
            var b = Btn(L(new[] { "left", "right", "top", "bottom" }[i]) + ": " + text, () => vm.Select(-2 - side), row);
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
        zoom = Math.Max(.001, Math.Min((size.Width - 230) / p.Width, (size.Height - 110) / p.Height));
        double w = p.Width * zoom, h = p.Height * zoom;
        area = new((size.Width - w + 76) / 2, (size.Height - h - 12) / 2, w, h);
        Point[] centres = [new(area.Left,area.Center.Y),new(area.Right,area.Center.Y),
            new(area.Center.X,area.Top),new(area.Center.X,area.Bottom)];
        for (int i = 0; i < 4; i++)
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
        c.ClipRect(rect);
        c.SaveLayer();
        var shapes = preview == null ? p.Shapes : EditorViewModel.Replace(p.Shapes, target, preview);
        using var fill = new SKPaint { IsAntialias = true };
        void MaterialFill(Material m)
        {
            var end = m switch { Material.Steel => "#8d8a95", Material.Custom => "#40847e", Material.Copper => "#c4703f", _ => "#bfc3cf" };
            using var shader = SKShader.CreateLinearGradient(new(0, 0), new(rect.Width / 2, rect.Height),
                [SKColor.Parse(Swatch(m)), SKColor.Parse(end)], null, SKShaderTileMode.Clamp);
            fill.Shader = shader;
            fill.BlendMode = m == Material.Void ? SKBlendMode.Clear : SKBlendMode.SrcOver;
        }
        MaterialFill(p.Base); c.DrawRect(rect, fill);
        foreach (var s in shapes) { MaterialFill(s.Material); Draw(c, s, fill); }
        if (vm.Thermal && preview == null) PaintHeat(c, rect);
        c.Restore();
        pen.Style = SKPaintStyle.Stroke;
        for (int i = 0; i < shapes.Length; i++)
        {
            bool active = i == (preview == null ? vm.Selection : target);
            pen.Color = active ? C(Accent) : vm.Thermal ? SKColors.White.WithAlpha(115) : C(Soft);
            pen.StrokeWidth = (float)((active ? 2.5 : 1.2) / zoom);
            Draw(c, shapes[i], pen);
        }
        c.Restore();
        pen.Style = SKPaintStyle.Fill;
        for (int i = 0; i < 4; i++)
        {
            pen.Color = C(EdgeColor(p.Edges[i]));
            if (p.Edges[i].Type == Kind.Insulated) pen.Color = pen.Color.WithAlpha(95);
            var a = Bar(i);
            c.DrawRoundRect(new SKRect((float)a.Left, (float)a.Top, (float)a.Right, (float)a.Bottom), 4, 4, pen);
        }
        int selected = preview == null ? vm.Selection : target;
        if (selected >= 0)
        {
            var h = Handle(shapes[selected]);
            pen.Color = C(Accent); c.DrawCircle(h, 9, pen); pen.Color = C(PanelColor); c.DrawCircle(h, 6, pen);
        }
        if (vm.Thermal && preview == null) PaintProbes(c);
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
        if (e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var pt = e.GetPosition(this);
        if (Children.Skip(1).Any(b => b.Bounds.Contains(pt))) return;
        for (int i = 0; i < 4; i++) if (Bar(i).Inflate(2).Contains(pt)) { vm.Select(-2 - i); return; }
        bool Near(SKPoint a, double r) => Math.Pow(a.X - pt.X, 2) + Math.Pow(a.Y - pt.Y, 2) <= r * r;
        start = Local(pt);
        resize = vm.Selection >= 0 && Near(Handle(p.Shapes[vm.Selection]), 12);
        if (!resize && vm.Thermal) probe = Array.FindIndex(p.Probes, q => Near(Pixel(q.X, q.Y), 18));
        if (probe < 0)
        {
            target = resize ? vm.Selection : area.Contains(pt) ? p.Hit(start.X, start.Y) : -1;
            if (target < 0) { vm.Select(-1); return; }
        }
        e.Pointer.Capture(this); e.Handled = true;
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var pt = e.GetPosition(this);
        var q = Local(pt);
        string text = "";
        if (area.Contains(pt))
        {
            text = $"{q.X:F1}, {q.Y:F1} mm   ·   " + EditorWindow.MaterialName(p, p.At(q.X, q.Y));
            Readout(q, ref text);
        }
        hover.Text = text;
        if (e.Pointer.Captured != this || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (probe >= 0) { ProbeDrag(q, false); return; }
        if (target < 0) return;
        var s = p.Shapes[target];
        static double Snap(double x, double min, double max) => Math.Clamp(Math.Round(x), min, max);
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
        target = probe = -1; preview = null; Repaint();
    }
}
