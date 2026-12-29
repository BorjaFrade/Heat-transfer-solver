using Avalonia.Layout;
using System.Globalization;

namespace HeatEditor.App;

public partial class EditorViewModel
{
    public static T[] Replace<T>(T[] items, int index, T item)
    {
        var copy = items.ToArray();
        copy[index] = item;
        return copy;
    }
    public void Tool(string key)
    {
        if (key == "polygon") { BeginDrawing(key); return; }
        if (key == "fit") { Magnification = 1; Pan = default; Changed?.Invoke(); return; }
        var p = Model;
        var list = p.Shapes.ToList();
        if (key == "copy" && Selection < 0) return;
        if (key == "delete")
        {
            if (PointIndex >= 0) { RemovePoint(); return; }
            if (Selection < 0) return;
            list.RemoveAt(Selection);
            Edit(p with { Shapes = list.ToArray(), Sources = p.Sources.Where(l => l.Region != Selection).Select(l => l.Region > Selection ? l with { Region = l.Region - 1 } : l).ToArray() });
            return;
        }
        if (list.Count >= 256) return;
        double w = Math.Min(p.Width, 16), h = Math.Min(p.Height, 14);
        var s = key switch
        {
            "rect" => new Shape(false, Math.Floor((p.Width - w) / 2), Math.Floor((p.Height - h) / 2), w, h, Material.Aluminum),
            "circle" => new Shape(true, p.Width / 2, p.Height / 2, Math.Min(7, Math.Min(w, h)), 0, Material.Void),
            _ => p.Shapes[Selection]
        };
        if (key == "copy") s = s with { X = Math.Min(p.Width - 1, s.X + 4), Y = Math.Min(p.Height - 1, s.Y + 4) };
        list.Add(s);
        Thermal = false;
        Edit(p with { Shapes = list.ToArray() }, list.Count - 1);
    }
    public void SetShape(Shape shape) => Edit(Model with { Shapes = Replace(Model.Shapes, Selection, shape) }, Selection);
    public void SetEdge(Edge edge) => Edit(Model with { Edges = Replace(Model.Edges, -Selection - 2, edge) }, Selection);
    public void Order(int delta)
    {
        int i = Selection, j = i + delta;
        var copy = Model.Shapes.ToArray();
        (copy[i], copy[j]) = (copy[j], copy[i]);
        Edit(Model with { Shapes = copy, Sources = Model.Sources.Select(l => l.Region == i ? l with { Region = j } : l.Region == j ? l with { Region = i } : l).ToArray() }, j);
    }
}

public partial class EditorWindow
{
    readonly TextBlock hover = Label("", 13);
    PlateView? surface;
    int lastSelection = int.MinValue;
    partial void Populate(Grid work, Button run)
    {
        surface = new PlateView(vm, hover);
        work.Children.Insert(0, surface);
        work.Children.Add(ModelControls());
        hover.HorizontalAlignment = HorizontalAlignment.Center;
        hover.VerticalAlignment = VerticalAlignment.Bottom;
        hover.Foreground = Soft; hover.IsHitTestVisible = false;
        if (hover.Parent is Grid previous) previous.Children.Remove(hover);
        work.Children.Add(hover);
        var previousScroll = (inspector.Content as Border)?.Child as ScrollViewer;
        var scroll = new ScrollViewer { Content = Properties() };
        inspector.Content = Card(scroll, 16);
        if (previousScroll != null && previousScroll.Offset.Y > 0 && lastSelection == vm.Selection)
        {
            var offset = previousScroll.Offset; Dispatcher.UIThread.Post(() => scroll.Offset = offset, DispatcherPriority.Loaded);
        }
        lastSelection = vm.Selection;
        Dashboard(run);
    }
    partial void Dashboard(Button run);

    static Button Choice(string text, Action action, bool selected, Material? m = null, string? hint = null)
    {
        var content = Row(7);
        if (m is Material material) content.Children.Add(new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new(5),
            Background = Brush.Parse(PlateView.Swatch(material)),
            BorderBrush = Soft,
            BorderThickness = new(material == Material.Void ? 1 : 0)
        });
        var label = Label(text, 13, true);
        content.Children.Add(hint == null ? label : new StackPanel { Children = { label, Label(hint, 12) } });
        var b = Btn(text, action, content);
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        b.HorizontalContentAlignment = HorizontalAlignment.Left;
        b.Padding = new(9, 8);
        b.BorderBrush = selected ? Accent : Brushes.Transparent;
        b.BorderThickness = new(2);
        b.Background = selected ? Tint : Field;
        b.LostFocus += (_, _) => { b.BorderThickness = new(2); b.BorderBrush = selected ? Accent : Brushes.Transparent; };
        return b;
    }

    Control Properties()
    {
        var box = new StackPanel { Spacing = 6 };
        void Add(Control c) => box.Children.Add(c);
        void Section(string key) => Add(new TextBlock { Text = L(key), FontSize = 13, Foreground = Soft, Margin = new(0, 9, 0, 1) });
        var p = vm.Model;
        int i = vm.Selection;
        var fields = new Grid { ColumnDefinitions = new("*,*"), RowDefinitions = new("Auto,Auto"), ColumnSpacing = 7, RowSpacing = 6 };
        void Number(string key, double value, string unit, double min, double max, Action<double> apply)
        {
            var input = Named(new TextBox
            {
                Text = value.ToString(CultureInfo.CurrentCulture),
                FontSize = 15,
                Background = Field,
                BorderThickness = new(0),
                CornerRadius = new(10),
                Padding = new(8, 5)
            }, L(key) + " " + unit);
            var error = Label("", 11); error.Foreground = Accent; error.TextWrapping = TextWrapping.Wrap; error.IsVisible = false;
            bool pending = true;
            void Update(bool commit)
            {
                if (!pending) return;
                bool valid = double.TryParse(input.Text?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
                    && v >= min && v <= max;
                error.Text = string.Format(L("invalid"), min, max); error.IsVisible = !valid;
                if (commit && valid && value != v && vm.Model == p && vm.Selection == i)
                {
                    pending = false;
                    apply(v);
                }
            }
            input.TextChanged += (_, _) => Update(false);
            input.LostFocus += (_, _) => Update(true);
            input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Update(true); e.Handled = true; } };
            int n = fields.Children.Count;
            Place(fields, new StackPanel { Spacing = 3, Children = { Label(L(key) + " · " + unit, 12), input, error } }, n % 2, n / 2);
        }
        var heading = new Grid { ColumnDefinitions = new("*,Auto") };
        Place(heading, Label(L("conditions"), 13, true), 0);
        var addPoint = Btn(L(vm.PlacingPoint ? "cancel" : "addPoint"), vm.BeginPoint);
        addPoint.Padding = new(8, 6);
        addPoint.FontSize = 12;
        addPoint.Background = Tint;
        addPoint.Foreground = Accent;
        Place(heading, addPoint, 1);
        Add(heading);
        if (!p.OneDimensional && i >= -1) Add(ContourPanel(p, i));
        if (vm.PlacingPoint) Add(Label(L("pointHint"), 13, true));
        var sides = new Grid { ColumnDefinitions = new("*,*"), RowDefinitions = new("Auto,Auto,Auto"), RowSpacing = 5, ColumnSpacing = 6 };
        for (int j = p.OneDimensional ? 0 : 4; j < (p.OneDimensional ? 2 : 6); j++)
        {
            int side = j;
            var edge = p.Edges.ElementAtOrDefault(j) ?? new Edge();
            string info = p.Radial && j == 0 && p.Options.InnerRadius == 0 ? L("insulated") : edge.Type == Kind.Insulated ? L("insulated") :
                (edge.Type == Kind.Convection ? L("air") + " " : "") + $"{edge.Value:G5} °C";
            var choice = Choice(SideLabel(p, j), () => vm.Select(-2 - side), i == -2 - j, null, info);
            if (p.Radial && j == 0 && p.Options.InnerRadius == 0) choice.IsEnabled = false;
            choice.Padding = new(8, 4);
            Named(choice, SideLabel(p, j) + " " + info);
            Place(sides, choice, j % 2, j / 2);
        }
        Add(sides);
        Add(ProbeControls());
        Add(SourcePanel(p, i));
        if (vm.PlacingProbe) Add(Label(L("pickProbe"), 12, true));
        Add(new Border { Background = Line, Height = 1, Margin = new(0, 5) });
        if (vm.PointIndex >= 0)
        {
            int index = vm.PointIndex;
            var point = p.Points[index];
            Add(Label($"{L("point")} {index + 1}", 17, true));
            Add(Label(p.Solid(point.Position) ? L("pointInfo") : L("inactive"), 13));
            Add(Label($"x = {point.Position.X:G6} mm    y = {point.Position.Y:G6} mm", 13));
            Number("heat", point.Temperature, "°C", -200, 2000, value =>
                vm.Edit(p with { Points = EditorViewModel.Replace(p.Points, index, point with { Temperature = value }) }, i));
            Add(fields);
            Add(Btn(L("removePoint"), vm.RemovePoint));
            if (!p.OneDimensional) { Add(Note(L("singular"))); Add(Actions(("disk", () => vm.ConvertDisk(index, true)))); }
        }
        else if (i >= -1)
        {
            var s = i >= 0 ? p.Shapes[i] : null;
            var mat = s?.Material ?? p.Base;
            Add(Label(L(s == null ? p.Options.Geometry == GeometryKind.Plate ? "plate" : p.Options.Geometry.ToString().ToLowerInvariant() : s.Circle ? "circle" : s.Path != null ? "polygon" : "rect"), 17, true));
            Add(Label(s == null ? $"{p.SizeText} · {L("cell")} {(p.OneDimensional ? p.SpacingText : $"{p.Target:G4} mm")}" :
                mat == Material.Void ? L("voidInfo") : $"k = {Solver.K(mat, p.Custom)} W/(m·K)", 13));
            Section("material");
            var mats = new Grid { ColumnDefinitions = new("*,*"), RowDefinitions = new("Auto,Auto"), RowSpacing = 6, ColumnSpacing = 6 };
            foreach (var m in Enum.GetValues<Material>())
            {
                if (m == Material.Custom) continue;
                if (m == Material.Void && s == null) continue;
                Place(mats, Choice(L(m.ToString().ToLowerInvariant()), () =>
                {
                    if (s == null) vm.Edit(p with { Base = m }); else vm.SetShape(s with { Material = m });
                }, m == mat, m), (int)m % 2, (int)m / 2);
            }
            Add(mats);
            Add(Choice(MaterialName(p, Material.Custom), () =>
            {
                if (p.Custom == null) EditMaterial(true);
                else if (s == null) vm.Edit(p with { Base = Material.Custom });
                else vm.SetShape(s with { Material = Material.Custom });
            }, mat == Material.Custom, Material.Custom));
            if (s != null && s.Path == null)
            {
                Section("dimensions");
                Number(s.Circle ? "cx" : "x", s.X, "mm", 0, s.Circle ? p.Width : p.Width - 1, v => vm.SetShape(s with { X = v }));
                Number(s.Circle ? "cy" : "y", s.Y, "mm", 0, s.Circle ? p.Height : p.Height - 1, v => vm.SetShape(s with { Y = v }));
                Number(s.Circle ? "radius" : "width", s.W, "mm", 1, s.Circle ? Math.Min(p.Width, p.Height) : p.Width, v => vm.SetShape(s with { W = v }));
                if (!s.Circle) Number("height", s.H, "mm", 1, p.Height, v => vm.SetShape(s with { H = v }));
                Add(fields);
            }
        }
        else
        {
            int side = -i - 2;
            var edge = p.Edges[side];
            Add(Label(SideLabel(p, side), 17, true)); Add(Label(L("edgeInfo"), 13));
            foreach (var (kind, key) in new[] { (Kind.Temperature, "fixed"), (Kind.Convection, "convection"), (Kind.Insulated, "insulated") })
            {
                Add(Choice(L(key), () => vm.SetEdge(edge with { Type = kind }), edge.Type == kind, null, L(key + "Info")));
            }
            if (p.OneDimensional && edge.Type != Kind.Temperature) Add(HeatInput(edge, vm.SetEdge, EndArea(p, side)));
            if (edge.Type != Kind.Insulated)
            {
                Section("values");
                Number(edge.Type == Kind.Temperature ? "heat" : "air", edge.Value, "°C", -200, 2000, v => vm.SetEdge(edge with { Value = v }));
                if (edge.Type == Kind.Convection) Number("h", edge.H, "W/m²K", 1, 100000, v => vm.SetEdge(edge with { H = v }));
                Add(fields);
            }
        }
        for (int j = 0; j < p.Points.Length; j++)
        {
            int index = j;
            var pt = p.Points[j];
            string value = p.Solid(pt.Position) ? $"{pt.Temperature} °C" : L("inactive");
            Add(Choice($"{L("point")} {j + 1}  ·  {value}", () => vm.Select(-8 - index), i == -8 - j));
        }
        Section("layers");
        for (int j = p.Shapes.Length - 1; j >= -1; j--)
        {
            int index = j;
            var s = j < 0 ? null : p.Shapes[j];
            var layer = Choice(s == null ? L(p.Options.Geometry == GeometryKind.Plate ? "plate" : p.Options.Geometry.ToString().ToLowerInvariant()) : L(s.Circle ? "circle" : s.Path != null ? "polygon" : "rect") + " " + (j + 1), () => vm.Select(index), i == j, s?.Material ?? p.Base);
            layer.Background = i == j ? Field : Brushes.Transparent;
            layer.Padding = new(8, 5);
            if (i == j && i >= 0)
            {
                var row = new Grid { ColumnDefinitions = new("*,Auto,Auto") }; Place(row, layer, 0);
                foreach (int dir in new[] { 1, -1 })
                {
                    var b = Btn(L(dir == 1 ? "moveUp" : "moveDown"), () => vm.Order(dir), dir == 1 ? "↑" : "↓");
                    b.IsEnabled = i + dir >= 0 && i + dir < p.Shapes.Length;
                    Place(row, b, dir == 1 ? 1 : 2);
                }
                Add(row);
            }
            else Add(layer);
        }
        return box;
    }
}
