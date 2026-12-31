using System.Globalization;
using Avalonia.Layout;

namespace HeatEditor.App;

public partial class EditorViewModel
{
    public double Magnification = 1;
    public Vector Pan;
    public bool Flux;
    public string? Drawing;
    public readonly List<Position> Draft = [];
    public readonly HashSet<SideKey> Sides = [];
    public Edge? ClipboardEdge;
    CancellationTokenSource? building;
    GridData? previewGrid;
    public GridData? Triangulation => Frame?.Grid ?? previewGrid;
    public string? MeshError;
    public async void InvalidateGrid()
    {
        building?.Cancel(); previewGrid = null; MeshError = null;
        if (Model.OneDimensional) return;
        var source = building = new CancellationTokenSource();
        var p = Model;
        try
        {
            await Task.Delay(100, source.Token);
            var grid = await Task.Run(() => { using var solver = new PlanarSolver(p, source.Token); return solver.Grid; }, source.Token);
            if (source.IsCancellationRequested) return;
            previewGrid = grid;
            if (!ThermalSolver.Supports(p, out var reason)) MeshError = reason;
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { if (source.IsCancellationRequested) return; MeshError = ex.Message; }
        if (!HasSession && Drawing == null) Changed?.Invoke();
    }
    public void BeginDrawing(string tool)
    {
        Pause(); Thermal = false; PlacingPoint = PlacingProbe = false;
        Draft.Clear(); Drawing = tool; Changed?.Invoke();
    }
    public void CancelDrawing() { Drawing = null; Draft.Clear(); }
    public bool DrawKey(Key key)
    {
        if (Drawing == null) return false;
        if (key == Key.Back) { if (Draft.Count > 0) Draft.RemoveAt(Draft.Count - 1); }
        else if (key == Key.Escape) CancelDrawing();
        else if (key == Key.Enter && Drawing is "polygon" or "outline" && Draft.Count >= 3)
        {
            var shape = Shape.Polygon(Draft.ToArray(), Drawing == "outline" ? Model.Base : Material.Aluminum);
            if (Drawing == "outline") Edit(Model with { Outline = shape });
            else Edit(Model with { Shapes = [.. Model.Shapes, shape] }, Model.Shapes.Length);
            return true;
        }
        else return false;
        Changed?.Invoke(); return true;
    }
    public void DrawPoint(Position q)
    {
        if (Drawing is "lineSource" or "spotSource")
        {
            if (!Model.Solid(q)) return;
            if (Drawing == "lineSource" && Draft.Count == 0) { Draft.Add(q); Changed?.Invoke(); return; }
            if (Draft.Count > 0 && Draft[0] == q) return;
            var l = Draft.Count == 0 ? new Source(5, A: q) : new Source(5, A: Draft[0], B: q);
            Edit(Model with { Sources = [.. Model.Sources, l] }); return;
        }
        if (Draft.Count == 0 || Draft[^1] != q) Draft.Add(q);
        Changed?.Invoke();
    }
    public void PickSide(SideKey key, bool multi = false)
    {
        if (!multi || Selection != key.Shape) Sides.Clear();
        Selection = key.Shape;
        var path = Model.Boundary(key.Shape);
        bool add = !Sides.Contains(key);
        var selection = path[key.Index].Group is int group
            ? Model.Keys(key.Shape).Where(k=>path[k.Index].Group==group) : new[] {key};
        foreach (var k in selection) { if (add) Sides.Add(k); else Sides.Remove(k); }
        Changed?.Invoke();
    }
    public void ApplySides(Func<SideKey, Edge, Edge> apply)
    {
        History.Commit(Model.ChangeSides(Sides, apply)); Reset(); Changed?.Invoke();
    }
    public void SelectAllSides(int i)
    {
        Sides.Clear(); Sides.UnionWith(Model.Keys(i).Where(k => Triangulation == null || Triangulation.Area(k, Model) > 0)); Changed?.Invoke();
    }
    public void SetPath(int i, Side[] path)
    {
        var shape = Model.Region(i);
        var next = Model.ChangeRegion(i, shape with { Path = path });
        History.Commit(next); Sides.RemoveWhere(k => k.Index >= path.Length); Reset(); Changed?.Invoke();
    }
    public void ConvertDisk(int i, bool point)
    {
        var q = point ? Model.Points[i].Position : Model.Sources[i].A!.Value;
        var disk = new Shape(true, q.X, q.Y, Math.Min(1, Math.Min(Model.Width, Model.Height) / 4), 0, Model.At(q.X, q.Y));
        var p = Model with { Shapes = [.. Model.Shapes, disk] };
        if (point)
        {
            var t = p.Points[i].Temperature;
            p = p with { Points = p.Points.Where((_, j) => j != i).ToArray() };
            p = p.ChangeRegion(p.Shapes.Length - 1, disk with { FixedTemperature = t });
        }
        else p = p with { Sources = Replace(p.Sources, i, new Source(p.Sources[i].Power, Region: p.Shapes.Length - 1) { Variation = p.Sources[i].Variation }) };
        Edit(p, p.Shapes.Length - 1);
    }
}

public partial class EditorWindow
{
    static TextBlock Note(string s) => new() { Text = s, Foreground = Soft, FontSize = 12, TextWrapping = TextWrapping.Wrap };
    static StackPanel Stack(params Control[] controls)
    {
        var box = new StackPanel { Spacing = 5 }; foreach (var c in controls) box.Children.Add(c); return box;
    }
    static WrapPanel Actions(params (string key, Action action)[] items)
    {
        var row = new WrapPanel();
        foreach (var item in items) { var b = Btn(L(item.key), item.action); b.FontSize = 12; b.Padding = new(7, 5); b.Margin = new(0, 0, 4, 4); row.Children.Add(b); }
        return row;
    }
    static Control ValueBox(string key, double value, string units, Action<double> change, double min = -1e12, double max = 1e12)
    {
        var box = Named(new TextBox { Text = value.ToString("G9", CultureInfo.InvariantCulture), Background = Field, Padding = new(6, 3), MinHeight = 28 }, L(key));
        bool edited = false;
        box.TextChanged += (_, _) => edited = box.IsFocused;
        void Apply()
        {
            if (!edited) return;
            if (!double.TryParse(box.Text?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || !double.IsFinite(v) || v < min || v > max)
            { box.BorderBrush = Accent; ToolTip.SetTip(box, string.Format(L("invalid"), min, max)); return; }
            edited = false; if (v != value) change(v);
        }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Apply(); } };
        box.LostFocus += (_, _) => Apply();
        return Stack(Note(L(key) + "  " + units), box);
    }
    static double EndArea(Plate p, int side)
    {
        double r = (p.Options.InnerRadius + side * p.Width) / 1000;
        return p.Options.Geometry switch { GeometryKind.Cylinder => 2 * Math.PI * r, GeometryKind.Sphere => 4 * Math.PI * r * r, _ => 1 };
    }
    Control HeatInput(Edge e, Action<Edge> edit, double area)
    {
        if (area <= 0) return Note(L("covered"));
        return Stack(ValueBox("applied", e.Total ? e.Heat / area : e.Heat, "W/m²", v => edit(e with { Heat = v, Total = false })),
            ValueBox("totalHeat", e.Total ? e.Heat : e.Heat * area, "W", v => edit(e with { Heat = v, Total = true })));
    }
    internal static string Description(Edge e) => e.Type switch { Kind.Temperature => $"T  {e.Value:G4} °C", Kind.Convection => $"h  {e.H:G4} · {e.Value:G4} °C", _ => "∥ " + L("insulated") };
    void MakeOutline(Plate p, string kind)
    {
        double w = p.Width, h = p.Height;
        Shape? s = kind switch
        {
            "circle" => new Shape(true, w / 2, h / 2, Math.Min(w, h) / 2, 0, p.Base),
            "L" => Shape.Polygon([new(0, 0), new(.4 * w, 0), new(.4 * w, .6 * h), new(w, .6 * h), new(w, h), new(0, h)], p.Base),
            "T" => Shape.Polygon([new(0, 0), new(w, 0), new(w, .3 * h), new(.65 * w, .3 * h), new(.65 * w, h), new(.35 * w, h), new(.35 * w, .3 * h), new(0, .3 * h)], p.Base),
            _ => null
        };
        vm.Edit(p with { Outline = s });
    }
    Control ContourPanel(Plate p, int i)
    {
        var box = Stack(); void Add(Control c) => box.Children.Add(c);
        if (gridPending()) Add(Note(L("checking")));
        bool gridPending() => vm.MeshError == null && vm.Triangulation == null;
        if (vm.MeshError != null) Add(Note(vm.MeshError));
        if (vm.Drawing != null) Add(Note(L(vm.Drawing is "outline" or "polygon" ? "polygonHelp" : "sourceHelp")));
        if (p.Spherical) Add(Note(L("section")));
        if (i < 0 && !vm.Thermal && !p.Spherical) Add(Actions(("rect", () => MakeOutline(p, "rect")), ("circle", () => MakeOutline(p, "circle")), ("L", () => MakeOutline(p, "L")), ("T", () => MakeOutline(p, "T")), ("outline", () => vm.BeginDrawing("outline"))));
        var shape = p.Region(i); var path = p.Boundary(i);
        Add(Actions(("allSides", () => vm.SelectAllSides(i)), ("clearSides", () => vm.Select(i))));
        var grid = vm.Triangulation;
        if (vm.Sides.Count > 0)
        {
            var k = vm.Sides.First(); var e = p.Get(k);
            void Change(Edge next) => vm.ApplySides((_, _) => next);
            void Type(Kind kind) => vm.ApplySides((_, bc) => bc with { Type = kind });
            if (grid != null && vm.Sides.All(key => grid.Area(key, p) > 0))
            {
                Add(Actions(("insulated", () => Type(Kind.Insulated)), ("fixed", () => Type(Kind.Temperature)), ("convection", () => Type(Kind.Convection))));
                if (e.Type != Kind.Insulated) Add(ValueBox(e.Type == Kind.Temperature ? "heat" : "air", e.Value, "°C", v => Change(e with { Value = v }), -273.15, 1e6));
                if (e.Type == Kind.Convection) Add(ValueBox("h", e.H, "W/(m² K)", v => Change(e with { H = v }), .001, 1e9));
                if (e.Type != Kind.Temperature) Add(HeatInput(e, Change, grid.Area(k, p)));
                Add(Actions(("copySide", () => vm.ClipboardEdge = e), ("pasteSide", () => { if (vm.ClipboardEdge != null) Change(vm.ClipboardEdge); })));
            }
            else Add(Note(L(grid == null ? "checking" : "covered")));
            if (vm.Sides.Count == 1)
            {
                var side = path[k.Index];
                void Set(Side next) => vm.SetPath(i, EditorViewModel.Replace(path, k.Index, next));
                Add(Actions(("split", () => vm.Edit(p.Split(k), i))));
                Add(ValueBox("sideSize", side.Spacing ?? 0, "mm", v => Set(side with { Spacing = v == 0 ? null : v }), 0, 10000));
                if (!shape.Circle && !vm.Thermal)
                {
                    int j = (k.Index + 1) % path.Length;
                    var a = side.Start; var b = path[j].Start;
                    double angle = Math.Atan2(b.Y - a.Y, b.X - a.X), length = Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2));
                    void Move(double len, double t) => vm.SetPath(i, EditorViewModel.Replace(path, j, path[j] with { Start = new(a.X + len * Math.Cos(t), a.Y + len * Math.Sin(t)) }));
                    Add(ValueBox("lengthMm", length, "mm", v => Move(v, angle), .001, 10000));
                    Add(ValueBox("bearing", angle * 180 / Math.PI, "°", v => Move(length, v * Math.PI / 180), -360, 360));
                    Add(ValueBox("sweep", side.Sweep, "°", v => Set(side with { Sweep = v }), -359, 359));
                    Add(Actions(("insertVertex", () =>
                    {
                        var q = shape.Along(k.Index, .5); var list = path.ToList();
                        list[k.Index] = side with { Sweep = side.Sweep / 2 };
                        list.Insert(k.Index + 1, list[k.Index] with { Id = path.Max(s => s.Id) + 1, Start = new(q.X - shape.X, q.Y - shape.Y) });
                        vm.SetPath(i, list.ToArray());
                    }
                    ),
                        ("removeVertex", () => { if (path.Length > 3) vm.SetPath(i, path.Where((_, j) => j != k.Index).ToArray()); }
                    )));
                }
            }
        }
        if (i>=0 && p.Options.Geometry==GeometryKind.Block && !vm.Thermal)
        {
            Add(ValueBox("fromZ",shape.FromZ??0,"mm",z=>vm.Edit(p.ChangeRegion(i,shape with { FromZ=z==0?null:z }),i),0,(shape.ToZ??p.Depth)-.000001));
            Add(ValueBox("toZ",shape.ToZ??p.Depth,"mm",z=>vm.Edit(p.ChangeRegion(i,shape with { ToZ=z==p.Depth?null:z }),i),(shape.FromZ??0)+.000001,p.Depth));
        }
        var keys=p.Keys(i).DistinctBy(k=>path[k.Index].Group is int id ? (id,-1,-1) : (-1,k.Index,k.Part)).ToArray();
        var list = Stack();
        void Page(int offset)
        {
            list.Children.Clear();
            if (offset>0) list.Children.Add(Btn(L("previousSides"),()=>Page(offset-50)));
            foreach (var k in keys.Skip(offset).Take(50))
        {
            var e = p.Get(k);
            string label = $"{k.Index + 1}.{k.Part + 1}  {Description(e)}";
            if (grid != null && grid.Area(k, p) == 0) label += " · " + L("covered");
            var b = Choice(label, () => vm.PickSide(k, true), vm.Sides.Contains(k)); b.Padding = new(5, 3);
            list.Children.Add(b);
        }
            if (offset+50<keys.Length) list.Children.Add(Btn(L("nextSides"),()=>Page(offset+50)));
        }
        Page(0);
        Add(new ScrollViewer { MaxHeight = 145, Content = list });
        if (!vm.Thermal)
        {
            var fields = Stack(ValueBox("shapeSize", shape.Spacing ?? 0, "mm", v => vm.Edit(p.ChangeRegion(i, shape with { Spacing = v == 0 ? null : v }), i), 0, 10000),
                ValueBox("snap", p.Snap, "mm", v => vm.Edit(p with { Snap = v }, i), 0, 1000));
            if (shape.FixedTemperature is double fixedT) fields.Children.Add(ValueBox("heat", fixedT, "°C", v => vm.Edit(p.ChangeRegion(i, shape with { FixedTemperature = v }), i), -273.15, 1e6));
            if (shape.Circle && shape.Path != null) fields.Children.Add(ValueBox("radius", shape.W, "mm", v => vm.Edit(p.ChangeRegion(i, shape with { W = v }), i), .001, 10000));
            if (!shape.Circle) fields.Children.Add(ValueBox("rotate", 0, "°", v =>
            {
                var (sin, cos) = Math.SinCos(v * Math.PI / 180);
                double x = path.Average(s => s.Start.X), y = path.Average(s => s.Start.Y);
                vm.SetPath(i, path.Select(s => s with { Start = new(x + cos * (s.Start.X - x) - sin * (s.Start.Y - y), y + sin * (s.Start.X - x) + cos * (s.Start.Y - y)) }).ToArray());
            }, -360, 360));
            Add(new Expander { Header = L("geometry"), Content = fields, HorizontalAlignment = HorizontalAlignment.Stretch });
        }
        return box;
    }
    TextBlock rates = Note("");
    void UpdateRates()
    {
        if (vm.Frame is not { } f) return;
        var factor = vm.Model.PerMetre ? 1000 / vm.Model.ThicknessMm : 1;
        string unit = vm.Model.PerMetre ? "W/m" : "W";
        string Name(string name)
        {
            if (name.StartsWith("Side(") && int.TryParse(name[5..^1], out int index) && f.Grid != null)
            {
                var k = f.Grid.Keys[index]; return $"{L("side")} {k.Shape + 1} / {k.Index + 1}.{k.Part + 1}";
            }
            return name;
        }
        rates.Text = string.Join("\n", f.Balance.Select(kv => $"{Name(kv.Key)}   {factor * kv.Value:G6} {unit}"));
        if(vm.Model.Physics!=null) rates.Text+=$"\nΔQ   {factor*(f.Balance.Values.Sum()-2*f.Balance.GetValueOrDefault("Stored")):G6} {unit}";
    }
    int openSource = -1;
    void VariationFields(StackPanel fields, Source l, string units, Action<Source, double?> set)
    {
        string[] keys = ["constant", "table", "pulses", "sine", "decay"];
        var v = l.Variation;
        var choice = Named(new ComboBox
        {
            ItemsSource = keys.Select(L).ToArray(), SelectedIndex = v == null ? 0 : 1 + (int)v.Type,
            Background = Field, FontSize = 12, Padding = new(8, 4), MinHeight = 28, HorizontalAlignment = HorizontalAlignment.Stretch
        }, L("overTime"));
        double end = vm.Model.Options.FinalTime;
        // A repeating source never settles, so it needs a final time.
        void Change(Source next) => set(next, end == 0 && next.Variation?.Periodic == true
            ? 10 * (next.Variation.Type == VariationKind.Table ? next.Variation.Points![^1][0] : next.Variation.Period) : null);
        choice.SelectionChanged += (_, _) =>
        {
            int i = choice.SelectedIndex - 1;
            if (i < -1 || i == (v == null ? -1 : (int)v.Type)) return;
            double span = end > 0 ? end : 600;
            Variation? next = i switch
            {
                -1 => null,
                (int)VariationKind.Table => new(VariationKind.Table) { Points = [[0, 0], [span / 10, l.Power], [span / 2, l.Power], [span / 2, 0]] },
                (int)VariationKind.Pulses => new(VariationKind.Pulses) { Period = span / 5, On = span / 10 },
                (int)VariationKind.Sine => new(VariationKind.Sine) { Period = span / 5 },
                _ => new(VariationKind.Decay) { Period = span / 10, Start = span / 4 }
            };
            Change(l with { Variation = next });
        };
        fields.Children.Add(Stack(Note(L("overTime")), choice));
        if (v == null) return;
        fields.Children.Add(new PowerCurve(l, units));
        if (v.Type == VariationKind.Table) { TableFields(this, fields, l, units, Change); return; }
        void Time(string key, double value, Func<double, Variation> next, double min, double max = 1e10) =>
            fields.Children.Add(ValueBox(key, value, "s", x => Change(l with { Variation = next(x) }), min, max));
        fields.Children.Add(ValueBox("lowPower", v.Low, units, x => Change(l with { Variation = v with { Low = x } })));
        if (v.Type == VariationKind.Pulses) Time("onTime", v.On, x => v with { On = x }, 1e-6, v.Period * (1 - 1e-9));
        Time(v.Type == VariationKind.Decay ? "timeConstant" : "period", v.Period, x => v with { Period = x },
            v.Type == VariationKind.Pulses ? v.On * (1 + 1e-9) : 1e-6);
        Time("startTime", v.Start, x => v with { Start = x }, 0);
    }
    internal static void TableFields(Window owner, StackPanel fields, Source l, string units, Action<Source> change,bool property=false)
    {
        var v = l.Variation!;
        string Format(double x) => x.ToString("R", CultureInfo.InvariantCulture);
        var text = Named(new TextBox
        {
            Text = string.Join("\n", v.Points!.Select(r => Format(r[0]) + "  " + Format(r[1]))), AcceptsReturn = true, AcceptsTab = true,
            Background = Field, FontSize = 12, Padding = new(6, 4), MaxHeight = 150, MinHeight = 70
        }, L("table"));
        var error = Note(""); error.Foreground = Accent; error.IsVisible = false;
        void Use(string data)
        {
            try
            {
                var rows = Variation.Parse(data,property);
                change(l with { Power = rows.MaxBy(r => Math.Abs(r[1]))![1], Variation = v with { Points = rows } });
            }
            catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException) { error.Text = e.Message; error.IsVisible = true; }
        }
        async Task Load()
        {
            try
            {
                var type = new Avalonia.Platform.Storage.FilePickerFileType("CSV, TXT, JSON") { Patterns = ["*.csv", "*.txt", "*.json"] };
                using var file = (await owner.StorageProvider.OpenFilePickerAsync(new() { Title = L("loadTable"), FileTypeFilter = [type] })).FirstOrDefault();
                if (file == null) return;
                using var reader = new StreamReader(await file.OpenReadAsync());
                Use(await reader.ReadToEndAsync());
            }
            catch (IOException e) { error.Text = e.Message; error.IsVisible = true; }
        }
        var repeat = new CheckBox { Content = L("repeat"), IsChecked = v.Repeat, FontSize = 12, Foreground = Fg };
        repeat.IsCheckedChanged += (_, _) =>
        {
            var next = v with { Repeat = repeat.IsChecked == true };
            if (next.Valid) change(l with { Variation = next });
        };
        fields.Children.Add(Stack(Note(property?$"{L("rows5")}  {units}":$"{L("tableRows")}  s, {units}"), text, error));
        fields.Children.Add(Actions(("applyTable", () => Use(text.Text ?? "")), ("loadTable", () => _ = Load())));
        if(!property)fields.Children.Add(repeat);
    }
    Control SourcePanel(Plate p, int selection)
    {
        var box = Stack();
        if (!p.OneDimensional)
        {
            if (vm.Triangulation?.Unbounded == true) box.Children.Add(Note(L("unbounded")));
            if (!p.Spherical) box.Children.Add(Actions(("lineSource", () => vm.BeginDrawing("lineSource")), ("spotSource", () => vm.BeginDrawing("spotSource"))));
        }
        if (p.OneDimensional && (p.Sources.Length > 0 || p.Edges.Take(2).Any(e => e.Heat != 0)))
        {
            // An insulated gap separates independent one-dimensional runs.
            bool sink = false, loaded = false;
            for (int j = 0; j <= p.Nx; j++)
            {
                Position q = p.Center(j);
                if (j == p.Nx || p.At(q.X, q.Y) == Material.Void)
                {
                    if (!sink && loaded) { box.Children.Add(Note(L("unbounded"))); break; }
                    sink = loaded = false; continue;
                }
                sink |= p.Points.Any(pt => p.Index(pt.Position) == j);
                loaded |= p.Sources.Any(l => (l.Region == -1 || l.Region == p.Hit(q.X, q.Y)) && l.Power != 0);
                if (j == 0 || j == p.Nx - 1)
                {
                    var e = p.Edges[j == 0 ? 0 : 1];
                    sink |= e.Type != Kind.Insulated; loaded |= e.Heat != 0;
                }
            }
        }
        if (selection >= -1 && p.Region(selection).Material != Material.Void)
            box.Children.Add(Actions((selection == -1 ? "whole" : "zone", () => { openSource = p.Sources.Length; vm.Edit(p with { Sources = [.. p.Sources, new(5, Region: selection)] }, selection); })));
        for (int i = 0; i < p.Sources.Length; i++)
        {
            int index = i; var l = p.Sources[i];
            void Set(Source next) => vm.Edit(p with { Sources = EditorViewModel.Replace(p.Sources, index, next) }, selection);
            bool spot = l.Region == null && l.B == null;
            string units = l.Total ? "W" : l.Region != null ? "W/m³" : "W/m²";
            var fields = Stack();
            if (l.Variation?.Type != VariationKind.Table) fields.Children.Add(ValueBox("power", l.Power, units, v => Set(l with { Power = v })));
            VariationFields(fields, l, units, (next, end) => vm.Edit(p with
            {
                Sources = EditorViewModel.Replace(p.Sources, index, next),
                Options = p.Options with { FinalTime = end ?? p.Options.FinalTime }
            }, selection));
            if (spot) { fields.Children.Add(Note(L("singular"))); fields.Children.Add(Actions(("disk", () => vm.ConvertDisk(index, false)))); }
            else fields.Children.Add(Actions((l.Total ? "densityMode" : "totalMode", () => Set(l with { Total = !l.Total }))));
            if (p.Nz > 1 && l.Region == null)
            {
                fields.Children.Add(ValueBox("fromZ", l.From, "mm", v => Set(l with { From = v }), 0, l.To ?? p.Depth));
                fields.Children.Add(ValueBox("toZ", l.To ?? p.Depth, "mm", v => Set(l with { To = v }), l.From, p.Depth));
            }
            fields.Children.Add(Actions(("delete", () => vm.Edit(p with { Sources = p.Sources.Where((_, j) => j != index).ToArray() }, selection))));
            var entry = new Expander
            {
                Header = $"{index + 1} · {L(spot ? "spotSource" : l.B != null ? "lineSource" : "zone")}  {l.Power:G4}{(l.Variation == null ? "" : " · " + L("varies"))}",
                Content = fields, IsExpanded = openSource == index, HorizontalAlignment = HorizontalAlignment.Stretch
            };
            // Edits rebuild this panel. Keep the entry in use open.
            entry.PropertyChanged += (_, e) => { if (e.Property == Expander.IsExpandedProperty) openSource = entry.IsExpanded ? index : openSource == index ? -1 : openSource; };
            box.Children.Add(entry);
        }
        if (!p.OneDimensional)
        {
            rates = Note(""); UpdateRates();
            (string, Action) flux = ("fluxView", () => { vm.Flux = !vm.Flux; surface?.Repaint(); });
            // Heat per metre has no meaning for a sphere.
            box.Children.Add(p.Spherical ? Actions(flux) : Actions(flux, ("units", () => { vm.History.Commit(p with { PerMetre = !p.PerMetre }); Refresh(); })));
            box.Children.Add(new Expander { Header = L("balance"), Content = rates, HorizontalAlignment = HorizontalAlignment.Stretch });
        }
        return box;
    }
}
