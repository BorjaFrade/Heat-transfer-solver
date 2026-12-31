using Avalonia.Layout;
using System.Globalization;

namespace HeatEditor.App;

public partial class EditorWindow
{
    async void ConfigureSimulation()
    {
        var dialog = new SettingsWindow(vm.Model, vm.Speed) { FontFamily = FontFamily, RequestedThemeVariant = ActualThemeVariant };
        if (await dialog.ShowDialog<Plate?>(this) is { } next)
        {
            vm.Speed = dialog.Speed;
            vm.Edit(next);
            vm.ShowSlice(next.Nz / 2);
        }
    }
    string SliceLabel(Plate p) => p.Nz > 1 ? $"z = {vm.SliceZ:G5} mm" : "";
}

sealed class SettingsWindow : Window
{
    async void CheckMesh()
    {
        if (candidate is not { } p || !applyEnabled) { notice.Text = L("checkFirst"); return; }
        using var cancel = new CancellationTokenSource();
        var output = Label(L("wait"), 14);
        var dialog = new Window {
            Title = L("checkMesh"), Width = 620, Height = 410, Background = Bg,
            Content = Card(new ScrollViewer { Content = output }, 16)
        };
        dialog.Closed += (_, _) => cancel.Cancel();
        var closed = dialog.ShowDialog(this);
        try
        {
            var rows = await Task.Run(() => MeshStudy.Check(p, cancel.Token));
            output.Text = L("meshColumns") + "\n" + string.Join("\n", rows.Select(r =>
                $"{r.Name}    {r.Coarse:G6}    {r.Normal:G6}    {r.Fine:G6}    ±{r.Estimate:G4}"));
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { output.Text = L("failed") + " " + e.Message; }
        await closed;
    }

    readonly Plate original;
    readonly TextBox thickness, growth, segments, across, edgeSize, holeSize;
    CancellationTokenSource? activePreview;
    readonly TextBox width, height, depth, inner, outer, initial, spacing, duration, step, rate;
    readonly ComboBox detail, stop, unit, precision, speed, mode, scheme, method;
    readonly CheckBox grid, accept;
    readonly TextBlock stats = Label("", 13, true), notice = Label("", 13), warning = Label("", 12), effective = Label("", 12), removed = Label("", 13);
    readonly MeshPreview drawing = new();
    readonly Dictionary<Control, StackPanel> fields = [];
    readonly Dictionary<Control, TextBlock> hints = [];
    readonly List<Button> shapes = [];
    readonly Button apply;
    GeometryKind kind;
    // Tubes and cylinders are drawn as circles on a plate.
    static readonly GeometryKind[] kinds = [GeometryKind.Bar, GeometryKind.Plate, GeometryKind.Block, GeometryKind.Sphere];
    Plate? candidate;
    bool ready;
    int revision;
    public Playback Speed => (Playback)speed.SelectedIndex;
    static string Format(double value) => value.ToString("G15", CultureInfo.InvariantCulture);
    static TextBlock Wrap(string value, int size = 12)
    {
        var label = Label(value, size); label.TextWrapping = TextWrapping.Wrap; return label;
    }

    public SettingsWindow(Plate p, Playback playback = Playback.Max)
    {
        original = p;
        var opt = p.Options;
        kind = opt.Geometry;
        Title = L("settings"); Width = 906; Height = 568; MinWidth = 740; MinHeight = 450;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Bg; Foreground = Fg;
        var layout = new Grid { Margin = new(14), RowDefinitions = new("Auto,*,Auto"), RowSpacing = 10 };
        Place(layout, Label(L("setup"), 21, true), 0);
        var columns = new Grid { ColumnDefinitions = new("1.15*,*"), ColumnSpacing = 12 };
        Place(layout, columns, 0, 1);
        var left = new StackPanel { Spacing = 10, Margin = new(0, 0, 8, 2) };
        Place(columns, new ScrollViewer { Content = left }, 0);
        var right = new StackPanel { Spacing = 8, Margin = new(0, 0, 8, 2) };
        Place(columns, new ScrollViewer { Content = right }, 1);
        var geo = Section(left, "geometry", ResetGeometry);
        var types = new Grid { ColumnDefinitions = new("*,*,*,*"), ColumnSpacing = 4 };
        string[] paths = ["M2 9H28V15H2Z", "M4 3H26V21H4Z", "M3 7H20V22H3ZM3 7L11 1H28V16L20 22M20 7L28 1", "M4 12A11 11 0 1 1 26 12A11 11 0 1 1 4 12M4 12Q15 20 26 12M15 1Q5 12 15 23"];
        for (int i = 0; i < kinds.Length; i++)
        {
            var type = kinds[i];
            var caption = L("shape" + type);
            var icon = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(paths[i]), Width = 30, Height = 24, Stroke = Accent, StrokeThickness = 1.6, HorizontalAlignment = HorizontalAlignment.Center };
            var label = Label(caption, 12); label.HorizontalAlignment = HorizontalAlignment.Center;
            var button = Btn(caption, () => { kind = type; Refresh(); }, new StackPanel { Spacing = 4, Children = { icon, label } });
            button.Name = type.ToString(); button.Padding = new(3, 7); button.HorizontalAlignment = HorizontalAlignment.Stretch;
            Place(types, button, i); shapes.Add(button);
        }
        geo.Children.Add(types);
        var dims = Pair(geo);
        width = Number(dims[0], "widthMm", p.Width, "widthHint");
        height = Number(dims[1], "heightMm", p.Height, "heightHint");
        double cavity = p.Spherical ? p.Shapes.Where(s => s.Material == Material.Void).Select(s => s.W).DefaultIfEmpty().Min() : 0;
        outer = Number(dims[0], p.Radial ? "outerMm" : "outerDiameter", p.Radial ? opt.InnerRadius + p.Width : 2 * (p.Outline is { Circle: true } o ? o.W : Math.Min(p.Width, p.Height) / 2), p.Radial ? "outerHint" : "diameterHint");
        inner = Number(dims[1], p.Radial ? "inner" : "innerDiameter", p.Radial ? opt.InnerRadius : 2 * cavity, p.Radial ? "innerHint" : "cavityHint");
        var extra = Pair(geo);
        initial = Number(extra[0], "startTemp", p.Initial, "startHint");
        depth = Number(extra[1], "depthMm", kind == GeometryKind.Block ? p.Depth : 10, "depthHint");
        var mesh = Section(left, "mesh", ResetMesh);
        var inputs = Pair(mesh);
        detail = Pick(inputs[0], "level", ["coarse", "normal", "fine", "custom"], (int)opt.Level, "levelHint");
        spacing = Number(inputs[1], "spacingMm", p.Cell, "spaceHint");
        thickness = Number(extra[1], "thickness", p.Thickness, "thicknessInfo");
        var controls = Pair(mesh);
        growth = Number(controls[0], "growth", p.Effective.Growth, "growthHint");
        segments = Number(controls[1], "segments", p.Effective.Segments, "segmentsHint");
        edgeSize = Number(controls[0], "edgeSize", p.Effective.Edge ?? 0, "autoSize");
        holeSize = Number(controls[1], "holeSize", p.Effective.Hole ?? 0, "autoSize");
        across = Number(controls[0], "across", p.Effective.Across, "acrossHint");
        Closed += (_, _) => activePreview?.Cancel();
        mesh.Children.Add(warning);
        mesh.Children.Add(Btn(L("checkMesh"), CheckMesh));
        var time = Section(left, "timeSection", ResetTime);
        stop = Pick(time, "stopAt", ["endOnly", "steadyOnly", "either"], opt.FinalTime == 0 ? 1 : opt.SteadyTolerance == 0 ? 0 : 2, "limitHint");
        var limits = Pair(time);
        duration = Number(limits[0], "endValue", opt.FinalTime > 0 ? opt.FinalTime : 60, "durationHint");
        unit = Pick(limits[1], "unit", ["s", "min", "h"], 0, "unitHint", false);
        var play = Pair(time);
        precision = Pick(play[0], "precision", ["low", "normal", "high"], opt.Accuracy switch { Accuracy.Low => 0, Accuracy.High => 2, _ => 1 }, "precisionHint");
        speed = Pick(play[1], "speed", ["1×", "10×", L("maxSpeed")], (int)playback, "speedHint", false);

        var preview = new StackPanel { Spacing = 7 };
        preview.Children.Add(Label(L("previewLabel"), 16, true));
        preview.Children.Add(drawing);
        preview.Children.Add(stats); preview.Children.Add(effective);
        preview.Children.Add(removed);
        accept = new CheckBox { Content = L("acceptRemoval"), Foreground = Fg };
        accept.IsCheckedChanged += (_, _) => EnableApply();
        preview.Children.Add(accept);
        right.Children.Add(Card(preview));
        var advanced = new StackPanel { Spacing = 9, Margin = new(0, 4) };
        var restore = Btn(L("defaults"), ResetAdvanced); restore.HorizontalAlignment = HorizontalAlignment.Right;
        advanced.Children.Add(restore);
        var steps = Pair(advanced);
        mode = Pick(steps[0], "stepMode", ["automatic", "fixedStep"], opt.Dt == 0 ? 0 : 1, "stepHint");
        step = Number(steps[1], "stepSec", opt.Dt > 0 ? opt.Dt : .1, "fixedHint");
        scheme = Pick(advanced, "integration", p.Physics?.Nonlinear==true?["explicit","implicit","bdf2","bdf3","semi5"]:["explicit", "implicit", "bdf2", "bdf3"], (int)opt.Scheme, "bdf2Hint");
        method = Pick(advanced, "linear", ["automatic", "cholesky", "cg", "lu", "qr"], (int)opt.Method, "methodHint");
        rate = Number(advanced, "steadyRate", opt.SteadyTolerance > 0 ? opt.SteadyTolerance : .002, "rateHint");
        grid = new CheckBox { Content = L("grid"), IsChecked = opt.Grid, Foreground = Fg };
        advanced.Children.Add(grid); advanced.Children.Add(Wrap(L("gridHint")));
        grid.IsCheckedChanged += (_, _) => Refresh();
        var expander = new Expander { Header = L("advanced"), Content = advanced, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        right.Children.Add(expander);
        expander.PropertyChanged += (_, e) =>
        {
            if (e.Property == Expander.IsExpandedProperty && expander.IsExpanded)
                Dispatcher.UIThread.Post(() => expander.BringIntoView(), DispatcherPriority.Background);
        };
        var shortcuts = Row();
        shortcuts.HorizontalAlignment = HorizontalAlignment.Right;
        foreach (var (key, section) in new[] { ("geometry", geo), ("mesh", mesh), ("timeSection", time) })
        {
            var jump = Btn(L(key), () =>
            {
                expander.IsExpanded = false;
                section.BringIntoView();
                if (key == "timeSection") stop.Focus();
                else if (key == "mesh") detail.Focus();
                else shapes[(int)kind].Focus();
            });
            jump.Name = "jump" + key;
            shortcuts.Children.Add(jump);
        }
        Place(layout, shortcuts, 0);
        var bottom = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        foreach (var label in new[] { stats, effective, warning, notice, removed }) label.TextWrapping = TextWrapping.Wrap;
        warning.Foreground = removed.Foreground = notice.Foreground = Accent;
        Place(bottom, notice, 0);
        var buttons = Row();
        var cancel = Btn(L("cancel"), () => Close()); cancel.IsCancel = true; buttons.Children.Add(cancel);
        apply = Btn(L("apply"), () => { if (candidate != null && applyEnabled) Close(candidate); });
        apply.IsDefault = true; apply.Background = Accent; apply.Foreground = Ink("#ffffff", "#2A0F1C"); buttons.Children.Add(apply);
        Place(bottom, buttons, 1); Place(layout, bottom, 0, 2);
        Content = new Border { Background = Bg, Child = layout };
        Closed += (_, _) => { ready = false; revision++; };
        ready = true; Refresh();
    }

    StackPanel Section(StackPanel parent, string title, Action reset)
    {
        var section = new StackPanel { Spacing = 7 };
        var top = new Grid { ColumnDefinitions = new("*,Auto") };
        var button = Btn(L("defaults"), reset); button.FontSize = 12; button.Padding = new(8, 5);
        Place(top, Label(L(title), 16, true), 0); Place(top, button, 1); section.Children.Add(top);
        parent.Children.Add(Card(section)); return section;
    }
    static StackPanel[] Pair(StackPanel parent)
    {
        var row = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 10 };
        var pair = new[] { new StackPanel(), new StackPanel() };
        Place(row, pair[0], 0); Place(row, pair[1], 1); parent.Children.Add(row); return pair;
    }
    void FieldGroup(StackPanel parent, string key, Control input, string hint)
    {
        input.Name = key;
        var help = Wrap(L(hint));
        hints[input] = help;
        fields[input] = new StackPanel { Spacing = 3, Children = { Label(L(key), 13, true), input, help } };
        parent.Children.Add(fields[input]);
    }
    ComboBox Pick(StackPanel parent, string key, string[] labels, int index, string hint, bool translate = true)
    {
        var combo = Named(new ComboBox
        {
            ItemsSource = translate ? labels.Select(L).ToArray() : labels,
            SelectedIndex = index,
            Background = Field,
            Foreground = Fg,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new(10)
        }, L(key));
        FieldGroup(parent, key, combo, hint);
        combo.SelectionChanged += (_, _) => Refresh();
        return combo;
    }
    TextBox Number(StackPanel parent, string key, double value, string hint)
    {
        var box = Named(new TextBox { Text = Format(value), Background = Field, Foreground = Fg, CornerRadius = new(10) }, L(key));
        FieldGroup(parent, key, box, hint);
        box.TextChanged += (_, _) => Refresh();
        return box;
    }
    void ResetGeometry() { kind = GeometryKind.Plate; width.Text = outer.Text = "100"; height.Text = "50"; depth.Text = "10"; inner.Text = "0"; initial.Text = "20"; Refresh(); }
    void ResetMesh() { detail.SelectedIndex = 1; Refresh(); }
    void ResetTime() { stop.SelectedIndex = 1; unit.SelectedIndex = 0; duration.Text = "60"; precision.SelectedIndex = 1; speed.SelectedIndex = 2; Refresh(); }
    void ResetAdvanced() { mode.SelectedIndex = method.SelectedIndex = 0; scheme.SelectedIndex = 2; step.Text = "0.1"; rate.Text = "0.002"; grid.IsChecked = false; Refresh(); }
    bool applyEnabled => candidate != null && (!accept.IsVisible || accept.IsChecked == true);
    void EnableApply() { if (ready) apply.IsEnabled = applyEnabled; }
    async void Refresh()
    {
        if (!ready) return;
        activePreview?.Cancel();
        activePreview = new();
        var token = activePreview.Token;
        int id = ++revision;
        candidate = null; accept.IsChecked = false;
        removed.IsVisible = accept.IsVisible = false;
        EnableApply();
        bool sphere = kind == GeometryKind.Sphere && !original.Radial;
        bool strip = kind == original.Options.Geometry && original.Radial;
        bool block = kind == GeometryKind.Block;
        bool single = kind == GeometryKind.Bar || strip;
        for (int i = 0; i < kinds.Length; i++)
        {
            bool chosen = kinds[i] == kind && !strip;
            shapes[i].Background = chosen ? Tint : Field;
            shapes[i].BorderBrush = chosen ? Accent : Line;
            shapes[i].BorderThickness = new(chosen ? 2 : 1);
        }
        fields[inner].IsVisible = fields[outer].IsVisible = strip || sphere;
        fields[width].IsVisible = !strip && !sphere; fields[height].IsVisible = !single && !sphere;
        ((TextBlock)fields[width].Children[0]).Text = L(single ? "lengthMm" : "widthMm");
        fields[depth].IsVisible = block;
        fields[thickness].IsVisible = kind == GeometryKind.Plate;
        foreach (var box in new[] { growth, segments, across, edgeSize, holeSize })
        {
            fields[box].IsVisible = !single; box.IsReadOnly = detail.SelectedIndex != 3;
        }
        if (growth.IsReadOnly)
        {
            growth.Text = "0.2"; segments.Text = detail.SelectedIndex switch { 0 => "16", 2 => "64", _ => "32" };
            across.Text = "3"; edgeSize.Text = holeSize.Text = "0";
        }
        spacing.IsReadOnly = detail.SelectedIndex != 3;
        fields[duration].IsVisible = fields[unit].IsVisible = stop.SelectedIndex != 1;
        fields[rate].IsVisible = stop.SelectedIndex != 0;
        bool fixedStep = mode.SelectedIndex == 1;
        fields[step].IsVisible = fixedStep;
        var integrator = (Integrator)scheme.SelectedIndex;
        precision.IsEnabled = !fixedStep && integrator != Integrator.Explicit;
        hints[precision].Text = precision.IsEnabled
            ? L("precisionHint") + new[] { " 0.5", " 0.1", " 0.02" }[precision.SelectedIndex] + " °C"
            : L(fixedStep ? "fixedAccuracy" : "stableStepHint");
        hints[scheme].Text = L(new[] { "feHint", "beHint", "bdf2Hint", "bdf3Hint", "semiHint5" }[(int)integrator]);
        hints[mode].Text = L(fixedStep ? "manualHint" : integrator == Integrator.Explicit ? "stableStepHint" : "stepHint");
        method.IsEnabled = integrator != Integrator.Explicit;
        method.Foreground = method.IsEnabled ? Fg : Soft;
        method.Background = method.IsEnabled ? Field : Ink("#EAEAEA", "#333333");
        ((TextBlock)fields[method].Children[0]).Foreground = method.IsEnabled ? Fg : Soft;
        hints[method].Text = L(method.IsEnabled ? "methodHint" : "unused");
        bool valid = true;
        double N(TextBox box, double min, double max)
        {
            bool ok = double.TryParse(box.Text?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= min && v <= max;
            box.BorderBrush = ok ? Line : Accent;
            if (!ok) valid = false;
            ToolTip.SetTip(box, ok ? null : string.Format(L("invalid"), min, max));
            return ok ? v : min;
        }
        hints[step].Text = L("fixedHint");
        notice.Text = warning.Text = stats.Text = effective.Text = "";
        try
        {
            double r = strip ? N(inner, 0, 100000) : 0;
            double w = strip ? N(outer, r + 1, r + 10000) - r : sphere ? N(outer, 1, 10000) : N(width, 1, 10000);
            double h = single ? original.Height : sphere ? w : N(height, 1, 10000);
            double cavity = sphere ? N(inner, 0, w * .999) : 0;
            double d = block ? N(depth, .01, 10000) : 0;
            double request = Mesh.Target(kind, w, h, d, (MeshLevel)detail.SelectedIndex, spacing.IsReadOnly ? 1 : N(spacing, .01, 10000));
            if (!single && spacing.IsReadOnly) request = Math.Min(w, h) / (detail.SelectedIndex switch { 0 => 6, 2 => 24, _ => 12 });
            if (spacing.IsReadOnly && spacing.Text != Format(request)) spacing.Text = Format(request);
            var options = original.Options with
            {
                Geometry = kind,
                Scheme = integrator,
                Method = (LinearMethod)method.SelectedIndex,
                Grid = grid.IsChecked == true,
                Level = (MeshLevel)detail.SelectedIndex,
                InnerRadius = r,
                Accuracy = precision.SelectedIndex switch { 0 => Accuracy.Low, 2 => Accuracy.High, _ => Accuracy.Normal },
                Dt = fixedStep ? N(step, 1e-14, 1e8) : 0,
                FinalTime = stop.SelectedIndex == 1 ? 0 : N(duration, 1e-14, 1e10) * new[] { 1, 60, 3600 }[unit.SelectedIndex],
                SteadyTolerance = stop.SelectedIndex == 0 ? 0 : N(rate, 1e-14, 100)
            };
            var temperature = N(initial, -200, 2000);
            if (!valid) throw new InvalidDataException("fields");
            var source = sphere ? original.AsSphere(w, cavity) : original;
            var p = Mesh.Resize(source, options, w, h, d, request, temperature);
            if (!single)
            {
                double? Size(TextBox b) { double v = N(b, 0, 10000); return v == 0 ? null : v; }
                p = p with
                {
                    Thickness = block || sphere ? source.Thickness : N(thickness, .001, 10000),
                    Refinement = new(N(growth, .001, 2), (int)N(segments, 8, 4096), (int)N(across, 1, 100), Size(edgeSize), Size(holeSize))
                };
                if (!valid) throw new InvalidDataException("fields");
            }
            // The hole of a sphere is set above and does not count as a new shape.
            int Drawn(Plate q) => q.Shapes.Count(s => !sphere || s.Material != Material.Void);
            int lostShapes = Math.Max(0, Drawn(original) - Drawn(p)), lostPoints = original.Points.Length - p.Points.Length, lostProbes = Math.Max(0, original.Probes.Length - p.Probes.Length);
            if (lostShapes + lostPoints + lostProbes > 0)
            {
                removed.Text = string.Format(L("removed"), lostShapes, lostPoints, lostProbes);
                removed.IsVisible = accept.IsVisible = true;
            }
            stats.Text = $"{p.Nx} × {p.Ny} × {p.Nz}  ·  {p.Count:N0} {L("cells")}\n{L("actual")}  {p.SpacingText}";
            effective.Text = L("checking");
            await Task.Delay(130);
            if (id != revision || token.IsCancellationRequested) return;
            var result = await Task.Run(() =>
            {
                var thin = Mesh.Thin(p).ToArray();
                var map = single ? MeshPreview.Sample(p) : new Material[1, 1];
                using IThermalSolver solver = single ? ThermalSolver.Create(p with { Options = options with { Dt = 0 } },token) : new PlanarSolver(p, token);
                return (solver.StepSize, thin, map, mesh: (solver as PlanarSolver)?.Grid);
            });
            if (id != revision) return;
            drawing.Update(p, result.map, result.mesh);
            var thinNames = result.thin.Select(pair => string.Format(L(pair.Wall ? "thinWall" : "thinShape"), pair.Index + 1)).ToList();
            if (block && p.Nz < 3) thinNames.Add(L("thinDepth"));
            if (p.Nx < 3 || (!single && p.Ny < 3)) thinNames.Add(L("thinPart"));
            if (thinNames.Count > 0) warning.Text = string.Format(L("thin"), string.Join(", ", thinNames));
            hints[step].Text = integrator == Integrator.Explicit ? $"{L("stableLimit")} {result.StepSize:G6} s" + (options.Dt > result.StepSize ? " " + L("splitHint") : "") : L("fixedHint");
            effective.Text = integrator == Integrator.Explicit ?
                $"{L("stableLimit")}  {result.StepSize:G6} s" + (options.Dt > result.StepSize ? "  " + L("splitHint") : "") :
                $"{L("initialStep")}  {(fixedStep ? options.Dt : result.StepSize):G6} s";
            if (result.mesh is { } data)
            {
                stats.Text = string.Format(L("meshStats"), data.Points.Length * p.Nz, data.Angle, data.Min * 1000, data.Max * 1000, data.Merged);
                if (integrator == Integrator.Explicit) effective.Text = $"{L("stableLimit")} {data.Limit:G5} s · {L("preferBdf")}";
            }
            candidate = p;
        }
        catch (Exception e)
        {
            if (id != revision) return;
            notice.Text = L(e.Message switch
            {
                "settings.memory" => "memory",
                "fixed_points" => "collision",
                "domain.size_mm" or "settings.layers" => "meshLimit",
                "settings.final_time" => "smallTime",
                _ => "invalidGeometry"
            });
            if (e is InvalidDataException && e.Message.Contains(" ")) notice.Text = e.Message;
            effective.Text = "";
            drawing.Update(null, null);
        }
        EnableApply();
    }
}

sealed class MeshPreview : Control
{
    Plate? model;
    Material[,]? map;
    public MeshPreview() { Height = 146; HorizontalAlignment = HorizontalAlignment.Stretch; }
    public static Material[,] Sample(Plate p)
    {
        int nx = Math.Min(240, p.Nx), ny = Math.Min(130, p.Ny);
        var cells = new Material[nx, ny];
        for (int i = 0; i < nx; i++) for (int j = 0; j < ny; j++)
        {
            var c = p.Center((int)((i + .5) * p.Nx / nx) + p.Nx * (int)((j + .5) * p.Ny / ny));
            cells[i, j] = p.At(c.X, c.Y);
        }
        return cells;
    }
    GridData? triangles;
    public void Update(Plate? p, Material[,]? cells, GridData? data = null) { triangles = data; model = p; map = cells; InvalidateVisual(); }
    public override void Render(DrawingContext c)
    {
        c.DrawRectangle(Field, null, new Rect(Bounds.Size), 10, 10);
        if (model is not { } p || map == null) return;
        double height = p.OneDimensional ? p.Width * .12 : p.Height;
        double scale = Math.Min((Bounds.Width - 18) / p.Width, (Bounds.Height - 18) / height);
        if (scale <= 0) return;
        double w = p.Width * scale, h = height * scale, x = (Bounds.Width - w) / 2, y = (Bounds.Height - h) / 2;
        if (triangles is { } data)
        {
            var coords = data.Points.Select(a => new Point(x + a[0] * 1000 * scale, y + a[1] * 1000 * scale)).ToArray();
            var meshPen = new Pen(Soft, .5);
            int stride = Math.Max(1, data.Triangles.Length / 12000);
            for (int i=0; i<data.Triangles.Length; i+=stride)
            {
                var tri = data.Triangles[i];
                for (int j = 0; j < 3; j++) c.DrawLine(meshPen, coords[tri[j]], coords[tri[(j + 1) % 3]]);
            }
            return;
        }
        int nx = map.GetLength(0), ny = map.GetLength(1);
        var brushes = p.Materials.Append(Material.Void).ToDictionary(m => m, m => m == Material.Void ? Field : new SolidColorBrush(Color.Parse(PlateView.Swatch(p,m))));
        for (int j = 0; j < ny; j++) for (int i = 0; i < nx;)
        {
            int end = i + 1;
            while (end < nx && map[end, j] == map[i, j]) end++;
            c.DrawRectangle(brushes[map[i, j]], null, new Rect(x + w * i / nx, y + h * j / ny, w * (end - i) / nx, h / ny + .1));
            i = end;
        }
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(95, 65, 58, 77)), .7);
        if (w / p.Nx >= 2) for (int i = 0; i <= p.Nx; i++) c.DrawLine(pen, new(x + i * w / p.Nx, y), new(x + i * w / p.Nx, y + h));
        if (h / p.Ny >= 2) for (int j = 0; j <= p.Ny; j++) c.DrawLine(pen, new(x, y + j * h / p.Ny), new(x + w, y + j * h / p.Ny));
    }
}
