using Avalonia.Layout;
using System.Globalization;
using System.Text.RegularExpressions;

namespace HeatEditor.App;

public partial class EditorViewModel
{
    internal static readonly string[] Colors = ["#B02A5F","#3986AB","#DD7711","#008C72","#8659D1","#847B11",
        "#3682F7","#CB5240","#617C38","#C462AA","#79829D","#46ACB2"];
    public bool PlacingProbe { get; private set; }
    public void BeginProbe()
    {
        CancelDrawing(); PlacingProbe = !PlacingProbe;
        PlacingPoint = false;
        Thermal = true;
        Changed?.Invoke();
    }
    public bool AddProbe(Position q)
    {
        if (!Model.Solid(q) || Model.Probes.Length >= Colors.Length) return false;
        string name = Enumerable.Range(0, 26).Select(n => ((char)('A' + n)).ToString())
            .First(n => !Model.ProbeNames.Contains(n, StringComparer.OrdinalIgnoreCase));
        string color = Colors.First(c => !Model.ProbeColors.Contains(c, StringComparer.OrdinalIgnoreCase));
        PlacingProbe = false;
        ChangeProbes([.. Model.Probes, Model.OneDimensional ? Model.Center(Model.Index(q)) : q], [.. Model.ProbeNames, name], [.. Model.ProbeColors, color]);
        return true;
    }
    public string ProbeLetter(int index) => Model.ProbeLetter(index);
    public string ProbeTitle(int index) => Model.ProbeTitle(index);
    public void RemoveProbe(int index)
    {
        ChangeProbes(Model.Probes.Where((_, i) => i != index).ToArray(), Model.ProbeNames.Where((_, i) => i != index).ToArray(),
            Model.ProbeColors.Where((_, i) => i != index).ToArray());
    }
}

static class ProbeMarks
{
    /// Short mark for the drawing: the name when it is one character, or else
    /// the first letter that no other probe uses.
    public static string ProbeLetter(this Plate p, int index)
    {
        var names = p.ProbeNames;
        if (names[index].Length == 1) return names[index];
        int position = names.Take(index).Count(n => n.Length > 1);
        return Enumerable.Range(0, 26).Select(n => ((char)('A' + n)).ToString())
            .Where(n => !names.Contains(n, StringComparer.OrdinalIgnoreCase)).ElementAt(position);
    }
    public static string ProbeTitle(this Plate p, int index) =>
        p.ProbeNames[index] is { Length: > 1 } name ? $"{p.ProbeLetter(index)} · {name}" : p.ProbeNames[index];
}

public partial class EditorWindow
{
    string SideLabel(Plate p, int i) => L(p.Radial && i < 2 ? i == 1 ? "outerEdge" : p.Options.InnerRadius == 0 ? "axis" : "innerEdge" : edges[i]);

    Control ModelControls()
    {
        var p = vm.Model;
        var tools = Row();
        var mode = Btn(L(p.Options.Geometry == GeometryKind.Plate ? "plate2" : p.Options.Geometry.ToString().ToLowerInvariant()) +
            $"  ·  {p.SizeText}  ·  {L("distance")} {(p.OneDimensional ? p.SpacingText : $"{p.Target:G4} mm")}  ▾", ConfigureSimulation);
        mode.Background = PanelColor; mode.FontSize = 12;
        tools.Children.Add(mode);
        if (p.Nz > 1)
        {
            // Each step is one layer, from the lower to the upper face.
            var slice = Named(new Slider
            {
                Minimum = 0, Maximum = p.Nz - 1, Value = vm.SliceIndex, TickFrequency = 1, IsSnapToTickEnabled = true,
                SmallChange = 1, LargeChange = Math.Max(1, p.Nz / 10), Width = 170, Name = "slice", VerticalAlignment = VerticalAlignment.Center
            }, L("slice"));
            var depth = Label(SliceLabel(p), 12, true); depth.MinWidth = 96;
            slice.ValueChanged += (_, _) =>
            {
                int layer = (int)Math.Round(slice.Value);
                if (layer == vm.SliceIndex) return;
                // Rebuilding the window here would take the slider from the pointer.
                vm.MoveSlice(layer); depth.Text = SliceLabel(p); surface?.Repaint();
            };
            var cut = Row(8);
            foreach (var c in new Control[] { Label(L("front"), 12), slice, Label(L("back"), 12), depth }) cut.Children.Add(c);
            tools.Children.Add(Card(cut, 4, 12));
        }
        tools.VerticalAlignment = VerticalAlignment.Top;
        tools.HorizontalAlignment = HorizontalAlignment.Center;
        return tools;
    }

    Control ProbeControls()
    {
        var row = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 6 };
        var menu = new MenuFlyout();
        var p = vm.Model;
        for (int i = 0; i < p.Probes.Length; i++)
        {
            int index = i;
            var q = p.Probes[i];
            string text = $"{vm.ProbeTitle(i)}   ·   {q.X:F1}, {q.Y:F1}" + (p.Nz > 1 ? $", {q.Z:F1}" : "") + " mm";
            var item = Named(new MenuItem { Header = text }, text);
            item.Click += (_, _) => EditProbe(index);
            menu.Items.Add(item);
        }
        var edit = Btn($"{L("probes")} ({p.Probes.Length}) ▾", () => { });
        edit.Flyout = menu; edit.IsEnabled = p.Probes.Length > 0;
        var add = Btn(L(vm.PlacingProbe ? "cancel" : "addProbe"), vm.BeginProbe);
        add.IsEnabled = p.Probes.Length < 12;
        foreach (var b in new[] { edit, add })
        {
            b.FontSize = 13; b.HorizontalAlignment = HorizontalAlignment.Stretch; b.Padding = new(6, 7);
        }
        Place(row, edit, 0); Place(row, add, 1);
        return row;
    }

    async void EditProbe(int i)
    {
        var p = vm.Model;
        var q = p.Probes[i];
        var dialog = new Window
        {
            Title = L("probe"),
            Width = 380,
            SizeToContent = SizeToContent.Height,
            Background = Bg,
            FontFamily = FontFamily,
            RequestedThemeVariant = ActualThemeVariant,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var stack = new StackPanel { Spacing = 8 };
        TextBox Input(string title, string text, bool visible = true)
        {
            var field = Named(new TextBox { Text = text, Background = Field, Foreground = Fg, CornerRadius = new(10) }, title);
            if (visible) { stack.Children.Add(Label(title)); stack.Children.Add(field); }
            return field;
        }
        var name = Input(L("probeName"), p.ProbeNames[i]);
        var color = Input(L("color"), p.ProbeColors[i]);
        var x = Input("x · mm", q.X.ToString());
        var y = Input("y · mm", q.Y.ToString(), !p.OneDimensional);
        var z = Input("z · mm", q.Z.ToString(), p.Nz > 1);
        var error = Label(L("probeError"), 12); error.IsVisible = false; error.Foreground = Accent; error.TextWrapping = TextWrapping.Wrap;
        stack.Children.Add(error);
        bool Coord(TextBox box, double max, out double v) => double.TryParse(box.Text?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 0 && v <= max;
        void Save()
        {
            string label = name.Text?.Trim() ?? "", hex = color.Text?.Trim() ?? "";
            if (label.Length is < 1 or > 12 || label.Any(char.IsControl) ||
                p.ProbeNames.Where((_, n) => n != i).Contains(label, StringComparer.OrdinalIgnoreCase) ||
                !Regex.IsMatch(hex, @"^#[0-9a-fA-F]{6}$") ||
                !Coord(x, p.Width, out double a) || !Coord(y, p.Height, out double b) || !Coord(z, p.Depth, out double c))
            {
                error.IsVisible = true; return;
            }
            vm.ChangeProbes(EditorViewModel.Replace(p.Probes, i, new Position(a, b, c)), EditorViewModel.Replace(p.ProbeNames, i, label),
                EditorViewModel.Replace(p.ProbeColors, i, hex));
            vm.ShowSlice(p.Slice(c)); dialog.Close();
        }
        var buttons = Row();
        buttons.Children.Add(Btn(L("delete"), () => { vm.RemoveProbe(i); dialog.Close(); }));
        buttons.Children.Add(Btn(L("cancel"), dialog.Close));
        var apply = Btn(L("apply"), Save); apply.IsDefault = true; apply.Background = Accent; apply.Foreground = Ink("#ffffff", "#231D2A");
        buttons.Children.Add(apply); stack.Children.Add(buttons);
        var panel = Card(stack, 20); panel.Margin = new(12); dialog.Content = panel;
        await dialog.ShowDialog(this);
    }
}
