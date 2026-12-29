using Avalonia.Layout;
using System.Globalization;

namespace HeatEditor.App;

public partial class EditorWindow
{
    async void ConfigureSimulation()
    {
        var dialog = new SettingsWindow(vm.Model) { FontFamily = FontFamily, RequestedThemeVariant = ActualThemeVariant };
        if (await dialog.ShowDialog<Plate?>(this) is { } next)
        {
            vm.Edit(next);
            vm.ShowSlice(next.Nz / 2);
        }
    }

    string SliceLabel(Plate p) => p.Nz > 1 ? $"z = {vm.SliceZ:G5} mm" : "";
}

sealed class SettingsWindow : Window
{
    readonly Plate original;
    readonly ComboBox geometry, scheme, method;
    readonly CheckBox mesh;
    readonly TextBox nx, ny, cell, layers, radius, initial, dt, end, rate, tolerance, iterations;
    readonly TextBlock preview = Label("", 14, true), error = Label("", 13), details = Label("", 13), hint = Label("", 13);
    readonly Button apply;
    readonly Dictionary<TextBox, Control> groups = [];
    bool ready;
    int revision;

    public SettingsWindow(Plate plate)
    {
        original = plate;
        var opt = plate.Options;
        Title = L("settings"); Width = 690; Height = 665; MinWidth = 620; MinHeight = 450;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Bg; Foreground = Fg;
        var layout = new Grid { Margin = new(16), RowDefinitions = new("Auto,*,Auto"), RowSpacing = 12 };
        Place(layout, Label(L("setup"), 22, true), 0);
        var columns = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 12 };
        var a = new StackPanel { Spacing = 10 };
        var b = new StackPanel { Spacing = 10 };
        Place(columns, Card(a, 18), 0); Place(columns, Card(b, 18), 1);
        Place(layout, new ScrollViewer { Content = columns }, 0, 1);
        a.Children.Add(Label(L("mesh"), 16, true));
        geometry = Pick(a, "geometry", new[] { "bar", "plate2", "block", "cylinder", "sphere" }.Select(L).ToArray(), (int)opt.Geometry);
        var sizes = new Grid { ColumnDefinitions = new("2*,*,*"), ColumnSpacing = 6 };
        a.Children.Add(sizes);
        TextBox Input(int column, string name, double value)
        {
            var panel = new StackPanel();
            Place(sizes, panel, column);
            return Number(panel, name, value);
        }
        cell = Input(0, "spacing", plate.Cell);
        nx = Input(1, "nx", plate.Nx);
        ny = Input(2, "ny", plate.Ny);
        // Square cells link both counts. Only the focused field drives the others.
        void Resize(TextBox source, double length)
        {
            if (!source.IsFocused) return;
            cell.Text = int.TryParse(source.Text, out int count) && count > 0 ?
                (length / count).ToString("R", CultureInfo.InvariantCulture) : "";
        }
        nx.TextChanged += (_, _) => Resize(nx, plate.Width);
        ny.TextChanged += (_, _) => Resize(ny, plate.Height);
        layers = Number(a, "depth", opt.Layers);
        radius = Number(a, "inner", opt.InnerRadius);
        initial = Number(a, "startTemp", plate.Initial);
        mesh = Named(new CheckBox { Content = L("grid"), IsChecked = opt.Grid, Foreground = Fg }, L("grid"));
        a.Children.Add(mesh);
        a.Children.Add(preview);
        a.Children.Add(details);
        b.Children.Add(Label(L("solver"), 16, true));
        scheme = Pick(b, "solver", [L("explicit"), L("implicit"), L("bdf2"), L("bdf3")], (int)opt.Scheme);
        method = Pick(b, "linear", ["Conjugate gradient", "Gauss–Seidel", "Banded LU", "Householder QR"], (int)opt.Method);
        dt = Number(b, "timeStep", opt.Dt);
        b.Children.Add(hint);
        tolerance = Number(b, "tol", opt.Tolerance);
        iterations = Number(b, "iter", opt.Iterations);
        end = Number(b, "until", opt.FinalTime);
        rate = Number(b, "steadyTol", opt.SteadyTolerance);
        b.Children.Add(Label(L("stopRule"), 12));
        var bottom = new Grid { ColumnDefinitions = new("*,Auto") };
        foreach (var label in new[] { error, hint, details, preview }) label.TextWrapping = TextWrapping.Wrap;
        error.Foreground = Accent;
        Place(bottom, error, 0);
        var buttons = Row();
        var cancel = Btn(L("cancel"), () => Close()); cancel.IsCancel = true; buttons.Children.Add(cancel);
        apply = Btn(L("apply"), () => { if (Read() is { } result) Close(result); });
        apply.IsDefault = true; apply.Background = Accent; apply.Foreground = Ink("#ffffff", "#2A0F1C"); buttons.Children.Add(apply);
        Place(bottom, buttons, 1); Place(layout, bottom, 0, 2);
        Content = new Border { Background = Bg, Child = layout };
        ready = true;
        Refresh();
    }

    ComboBox Pick(StackPanel parent, string key, string[] labels, int index)
    {
        var combo = Named(new ComboBox
        {
            ItemsSource = labels,
            SelectedIndex = index,
            Background = Field,
            Foreground = Fg,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new(10)
        }, L(key));
        parent.Children.Add(combo);
        combo.SelectionChanged += (_, _) => Refresh();
        return combo;
    }

    TextBox Number(StackPanel parent, string key, double value)
    {
        var box = Named(new TextBox { Text = value.ToString(CultureInfo.InvariantCulture), Background = Field, Foreground = Fg, CornerRadius = new(10) }, L(key));
        groups[box] = new StackPanel { Spacing = 3, Children = { Label(L(key), 13), box } };
        parent.Children.Add(groups[box]);
        box.TextChanged += (_, _) => Refresh();
        return box;
    }

    Plate? Read()
    {
        var kind = (GeometryKind)geometry.SelectedIndex;
        var integrator = (Integrator)scheme.SelectedIndex;
        var solver = (LinearMethod)method.SelectedIndex;
        bool iterative = integrator != Integrator.Explicit && solver is LinearMethod.CG or LinearMethod.GaussSeidel;
        groups[layers].IsVisible = kind == GeometryKind.Block;
        groups[radius].IsVisible = kind is GeometryKind.Cylinder or GeometryKind.Sphere;
        method.IsVisible = integrator != Integrator.Explicit;
        groups[iterations].IsVisible = groups[tolerance].IsVisible = iterative;
        hint.Text = L(method.IsVisible ? "implicitInfo" : "stable");
        details.Text = L(kind switch { GeometryKind.Bar => "oneInfo", GeometryKind.Cylinder or GeometryKind.Sphere => "radialInfo", _ => "meshInfo" });
        bool valid = true;
        double N(TextBox box, double min, double max, bool whole = false)
        {
            bool ok = double.TryParse(box.Text?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) &&
                v >= min && v <= max && (!whole || v == Math.Truncate(v));
            box.BorderBrush = ok ? Line : Accent;
            if (!ok) { valid = false; ToolTip.SetTip(box, string.Format(L("invalid"), min, max)); }
            else ToolTip.SetTip(box, null);
            return ok ? v : min;
        }
        try
        {
            var options = original.Options with
            {
                Geometry = kind,
                Scheme = integrator,
                Method = solver,
                Grid = mesh.IsChecked == true,
                Dt = N(dt, 0, 1e8),
                FinalTime = N(end, 0, 1e10),
                SteadyTolerance = N(rate, 0, 100),
                Tolerance = iterative ? N(tolerance, 1e-14, .01) : original.Options.Tolerance,
                Iterations = iterative ? (int)N(iterations, 1, 10000, true) : original.Options.Iterations,
                InnerRadius = groups[radius].IsVisible ? N(radius, 0, 100000) : 0,
                Layers = groups[layers].IsVisible ? (int)N(layers, 1, 1000, true) : original.Options.Layers
            };
            var p = original with { Options = options, Cell = N(cell, .01, Math.Min(original.Width, original.Height)), Initial = N(initial, -200, 2000) };
            ny.IsEnabled = !p.OneDimensional;
            if (!nx.IsFocused) nx.Text = p.Nx.ToString();
            if (!ny.IsFocused) ny.Text = p.Ny.ToString();
            if (!valid) throw new InvalidDataException("settings");
            options.Validate(p);
            Position Update(Position q) => new(q.X, p.OneDimensional ? p.Height / 2 : q.Y,
                p.Nz == 1 ? 0 : original.Nz == 1 ? p.Center((p.Nz / 2) * p.Plane).Z : Math.Min(q.Z, p.Depth));
            p = p with
            {
                Points = p.Points.Select(f => f with { Position = p.Center(p.Index(Update(f.Position))) }).ToArray(),
                Probes = p.Probes.Select(Update).ToArray()
            };
            error.Text = "";
            preview.Text = $"{p.Nx} × {p.Ny} × {p.Nz}  ·  {p.Count:N0} {L("cells")}";
            return p;
        }
        catch (InvalidDataException ex)
        {
            preview.Text = "";
            error.Text = L(ex.Message switch
            {
                "settings.QR" => "noQR",
                "settings.LU" => "noLU",
                "fixed_points" => "collision",
                "domain.cell_mm" or "domain.size_mm" => "meshError",
                _ => "settingsError"
            });
            return null;
        }
    }

    async void Refresh()
    {
        if (!ready) return;
        int id = ++revision;
        var p = Read();
        apply.IsEnabled = p != null;
        if (p == null) return;
        await Task.Delay(180);
        if (id != revision || !IsVisible) return;
        try
        {
            double actual = await Task.Run(() => { using var solver = new Solver(p); return solver.StepSize; });
            if (id == revision) preview.Text += $"\n{L("autoStep")}  {actual:G6} s";
        }
        catch (Exception e) { if (id == revision) { error.Text = e.Message; apply.IsEnabled = false; } }
    }
}
