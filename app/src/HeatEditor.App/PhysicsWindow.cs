using System.Globalization;
namespace HeatEditor.App;

sealed class PhysicsWindow : Window
{
    internal static async void Open(Window owner, Plate p, Action<Plate> apply)
    {
        var dialog = new PhysicsWindow(p) { FontFamily = owner.FontFamily, RequestedThemeVariant = owner.ActualThemeVariant };
        if (await dialog.ShowDialog<Plate?>(owner) is { } next) apply(next);
    }
    readonly StackPanel form = new() { Spacing = 9, Margin = new(18) };
    readonly StackPanel fields = new() { Spacing = 8 };
    readonly ComboBox target = new() { MinWidth = 320 };
    readonly TextBox instant = new();
    readonly TextBlock error = Label("", 13);
    readonly Plate plate;
    ThermalPhysics data;
    readonly Edge[] edges;
    readonly Source[] sources;
    internal PhysicsWindow(Plate p)
    {
        plate = p; sources = p.Sources.ToArray(); edges = p.PhysicsEdges(); data = p.Physics ?? new([]);
        Title = L("physics5"); Width = 470; Height = 620; Background = Field;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var layout = new Grid { RowDefinitions = new("*,Auto"), Background = Bg };
        Place(layout, new ScrollViewer { Content = form }, 0);
        Content = layout;
        var sides = p.UsesCells ? [] : Enumerable.Range(-1, p.Shapes.Length + 1).SelectMany(p.Keys).ToArray();
        string Name(int i)
        {
            if (p.Imported != null) return $"{L("zone3")} {i + 1}";
            if (p.OneDimensional) return L(i == 0 ? "left" : "right");
            if (i >= sides.Length) return L(i == sides.Length ? "front" : "back");
            var k = sides[i]; return $"{L("side")} {k.Shape + 1} / {k.Index + 1}.{k.Part + 1}";
        }
        var names = edges.Select((e, i) => $"{Name(i)} · {L(e.Type switch { Kind.Temperature => "fixed", Kind.Convection => "convection", _ => "insulated" })}")
            .Concat(p.Points.Select((_, i) => $"{L("pin3")} {i + 1}"))
            .Concat(Enumerable.Range(0, p.Imported?.File.Bodies.Length ?? 0).Select(i => $"{L("generation3")} {i + 1}"))
            .Concat(Enumerable.Range(0, p.Imported == null ? 0 : sources.Length).Select(i => $"{L("watts3")} {i + 1}")).ToArray();
        target.ItemsSource = names; target.SelectedIndex = data.Boundaries.FirstOrDefault()?.Index ?? 0;
        target.SelectionChanged += (_, _) => Refresh();
        if (data.Axes is { Count: > 0 }) { var info = Label(L("axes5"), 12); info.TextWrapping = TextWrapping.Wrap; form.Children.Add(info); }
        form.Children.Add(target); form.Children.Add(fields);
        form.Children.Add(Label(L("instant5"), 13));
        instant.Text = data.Instant?.ToString(CultureInfo.InvariantCulture);
        form.Children.Add(instant); Materials(); error.Foreground = Accent; error.TextWrapping = TextWrapping.Wrap;
        var apply = Btn(L("apply"), Save); apply.Name = "applyPhysics";
        var footer = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12, Margin = new(18, 8) };
        Place(footer, error, 0); Place(footer, apply, 1); Place(layout, footer, 0, 1);
        Refresh();
    }
    static TextBox Number(StackPanel panel, string title, double value, Action<double> set)
    {
        panel.Children.Add(Label(title, 13));
        var input = new TextBox { Text = value.ToString("G12", CultureInfo.InvariantCulture), Background = Field };
        input.TextChanged += (_, _) =>
        {
            bool valid = double.TryParse(input.Text?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v);
            input.Foreground = valid ? Fg : Accent; set(valid ? v : double.NaN);
        };
        panel.Children.Add(input); return input;
    }
    void Materials()
    {
        var list = plate.Used.ToArray();
        var panel = new StackPanel { Spacing = 8 };
        var select = new ComboBox { ItemsSource = list.Select(m => plate.Spec(m).Name).ToArray(), SelectedIndex = 0, MinWidth = 220 };
        var body = new StackPanel { Spacing = 7 };
        panel.Children.Add(select); panel.Children.Add(body);
        var axes = (data.Axes ?? []).ToDictionary(k => k.Key, k => k.Value.ToArray());
        var props = new Dictionary<int, ThermalProperty>(data.Properties ?? []);
        void Draw()
        {
            body.Children.Clear();
            if (select.SelectedIndex < 0) return;
            Material m = list[select.SelectedIndex]; int id = (int)m;
            var spec = plate.Spec(m);
            if (plate.Options.Geometry is not (GeometryKind.Cylinder or GeometryKind.Sphere))
            {
                var enable = new CheckBox { Content = L("direction5"), IsChecked = axes.ContainsKey(id) };
                body.Children.Add(enable);
                enable.IsCheckedChanged += (_, _) =>
                {
                    if (enable.IsChecked == true) axes[id] = [spec.Conductivity, spec.Conductivity, spec.Conductivity]; else axes.Remove(id);
                    data = data with { Axes = axes }; Draw();
                };
                if (axes.TryGetValue(id, out var k))
                {
                    var note = Label(L("axes5"), 12); note.TextWrapping = TextWrapping.Wrap; body.Children.Add(note);
                    foreach (var j in Enumerable.Range(0, 3)) Number(body, $"k{"xyz"[j]}  W/(m K)", k[j], x => { k[j] = x; data = data with { Axes = axes }; });
                }
            }
            var prop = props.GetValueOrDefault(id) ?? new();
            void Property(bool conductivity, double[][]? rows, string units, double initial)
            {
                void Update(double[][]? points)
                {
                    var next = conductivity ? prop with { K = points } : prop with { C = points };
                    if (next.K == null && next.C == null) props.Remove(id); else props[id] = next;
                    data = data with { Properties = props }; Draw();
                }
                var enabled = new CheckBox { Content = (conductivity ? "k(T)" : "c(T)") + " · " + units, IsChecked = rows != null };
                body.Children.Add(enabled);
                enabled.IsCheckedChanged += (_, _) => Update(enabled.IsChecked == true ? [[0, initial], [100, initial]] : null);
                if (rows == null) return;
                body.Children.Add(new PowerCurve(rows, units));
                EditorWindow.TableFields(this, body, new Source(initial) { Variation = new(VariationKind.Table) { Points = rows } }, units, l => Update(l.Variation!.Points), true);
            }
            Property(true, prop.K, "W/(m K)", spec.Conductivity); Property(false, prop.C, "J/(kg K)", spec.SpecificHeat);
        }
        select.SelectionChanged += (_, _) => Draw(); Draw();
        string[] names = plate.Imported?.Audit.Names ?? list.Select(m => plate.Spec(m).Name).ToArray();
        if (names.Length >= 2)
        {
            panel.Children.Add(Label(L("contact5"), 13));
            var a = new ComboBox { ItemsSource = names, SelectedIndex = 0 }; var b = new ComboBox { ItemsSource = names, SelectedIndex = 1 };
            panel.Children.Add(a); panel.Children.Add(b);
            var pair = new StackPanel { Spacing = 5 }; panel.Children.Add(pair);
            void ContactField()
            {
                pair.Children.Clear();
                int Key(int i) => plate.Imported == null ? (int)list[i] : i;
                int x = Key(a.SelectedIndex), y = Key(b.SelectedIndex);
                if (x == y) return;
                bool Match(Contact c) => (c.A, c.B) == (x, y) || (c.A, c.B) == (y, x);
                Number(pair, "Rc  m² K/W", data.Contacts?.FirstOrDefault(Match)?.Resistance ?? 0, r =>
                {
                    var others = (data.Contacts ?? []).Where(c => !Match(c));
                    data = data with { Contacts = (r == 0 ? others : others.Append(new(x, y, r))).ToArray() };
                });
            }
            a.SelectionChanged += (_, _) => ContactField(); b.SelectionChanged += (_, _) => ContactField(); ContactField();
        }
        form.Children.Add(new Expander { Header = L("material5"), Content = panel });
        var advanced = new StackPanel { Spacing = 6 };
        Number(advanced, L("tol5"), data.Tolerance, x => data = data with { Tolerance = x });
        Number(advanced, L("limit5"), data.IterationLimit, x => data = data with { IterationLimit = (int)x });
        form.Children.Add(new Expander { Header = L("advanced"), Content = advanced });
    }
    void Save()
    {
        try
        {
            data = data with { Instant = string.IsNullOrWhiteSpace(instant.Text) ? null : double.Parse(instant.Text, CultureInfo.InvariantCulture) };
            data.Validate(plate);
            bool active = data.Nonlinear || data.Tables().Any() || data.Contacts?.Length > 0 || data.Axes?.Count > 0 ||
                sources.Any(l => l.Variation != null) && (data.Instant != null || plate.Imported != null);
            var options = plate.Options;
            if (!data.Nonlinear && options.Scheme == Integrator.SemiImplicit) options = options with { Scheme = Integrator.BDF2 };
            Close(plate with { Physics = active ? data : null, Sources = sources, Options = options });
        }
        catch (Exception e) { error.Text = e.Message; }
    }
    void Table(string title, string unit, double initial, Variation? current, Action<Variation?> set)
    {
        var check = new CheckBox { Content = L(title) + " · " + L("table"), IsChecked = current != null };
        fields.Children.Add(check);
        check.IsCheckedChanged += (_, _) =>
        {
            set(check.IsChecked == true ? new Variation(VariationKind.Table) { Points = [[0, initial], [1, initial]] } : null);
            Refresh();
        };
        if (current == null) return;
        var source = new Source(initial) { Variation = current };
        fields.Children.Add(new PowerCurve(source, unit));
        EditorWindow.TableFields(this, fields, source, unit, l => { set(l.Variation); Refresh(); });
    }
    void Refresh()
    {
        fields.Children.Clear();
        int i = target.SelectedIndex;
        if (i < 0) return;
        if (i >= edges.Length)
        {
            int j = i - edges.Length;
            bool pin = j < plate.Points.Length;
            if (!pin) j -= plate.Points.Length;
            if (!pin && plate.Imported is { } solid && j >= solid.File.Bodies.Length)
            {
                int point = j - solid.File.Bodies.Length;
                var source = sources[point];
                Table("watts3", "W", source.Power, source.Variation, v => sources[point] = source with { Variation = v });
                return;
            }
            var map = new Dictionary<int, Variation>((pin ? data.Fixed : data.Generation) ?? []);
            Table(pin ? "temp3" : "generation3", pin ? "°C" : "W/m³", pin ? plate.Points[j].Temperature : plate.Imported!.File.WattsPerM3[j],
                map.GetValueOrDefault(j), v =>
                {
                    if (v == null) map.Remove(j); else map[j] = v;
                    data = pin ? data with { Fixed = map } : data with { Generation = map };
                });
            return;
        }
        var e = edges[i]; var b = data.Boundaries.FirstOrDefault(b => b.Index == i) ?? new(i);
        if (b.Emissivity > 0)
        {
            var warning = Label(L("cavity5"), 13); warning.TextWrapping = TextWrapping.Wrap; warning.Foreground = Accent; fields.Children.Add(warning);
        }
        void Set(BoundaryLaw law) { b = law; data = data with { Boundaries = data.Boundaries.Where(x => x.Index != i).Append(law).ToArray() }; }
        if (e.Type != Kind.Temperature)
        {
            var radiation = new CheckBox { Content = L("radiation5"), IsChecked = b.Emissivity > 0 };
            radiation.IsCheckedChanged += (_, _) => { Set(b with { Emissivity = radiation.IsChecked == true ? .9 : 0, Surroundings = null }); Refresh(); };
            fields.Children.Add(radiation);
            if (b.Emissivity > 0)
            {
                Number(fields, L("epsilon5"), b.Emissivity, x => Set(b with { Emissivity = x }));
                if (b.Surroundings == null) Number(fields, L("env5") + " °C", b.Environment, x => Set(b with { Environment = x }));
                Table("env5", "°C", b.Environment, b.Surroundings, v => Set(b with { Surroundings = v }));
            }
        }
        if (e.Type != Kind.Insulated) Table(e.Type == Kind.Convection ? "air" : "fixed", "°C", e.Value, b.Temperature, v => Set(b with { Temperature = v }));
        if (e.Type == Kind.Convection) Table("film3", "W/(m² K)", e.H, b.Film, v => Set(b with { Film = v }));
        if (e.Type != Kind.Temperature) Table("applied", e.Total ? "W" : "W/m²", e.Heat, b.Flux, v => Set(b with { Flux = v }));
    }
}
