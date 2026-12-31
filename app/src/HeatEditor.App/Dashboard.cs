using Avalonia.Layout;

namespace HeatEditor.App;

public partial class EditorWindow
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(34) };
    readonly TimeChart scrub = new();
    readonly TextBlock time = Named(Label("", 29, true), L("time")), status = Named(Label("", 13), L("status"));
    TextBlock[] readings = [];
    readonly StackPanel values = new() { Spacing = 2 };
    Button primary = null!;

    partial void Dashboard(Button run)
    {
        primary = run;
        var grid = new Grid { ColumnDefinitions = new(vm.Direct ? "190,0,*,230" : $"190,*,{(vm.Model.ProbeNames.Any(n => n.Length > 3) ? 150 : 86)},230"), ColumnSpacing = 12 };
        if (scrub.Parent is Grid old)
        {
            old.Children.Remove(scrub); ((ScrollViewer)values.Parent!).Content = null;
            ((StackPanel)time.Parent!).Children.Clear();
        }
        status.TextWrapping = TextWrapping.Wrap;
        status.Foreground = Soft; time.Foreground = Fg;
        Place(grid, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { time, status } }, 0);
        scrub.Recolor();
        Place(grid, scrub, 1);
        values.Children.Clear();
        readings = vm.Model.Probes.Select(_ => Label("", 12, true)).ToArray();
        foreach (var label in readings) values.Children.Add(label);
        Place(grid, new ScrollViewer { Content = values, VerticalAlignment = VerticalAlignment.Center, MaxHeight = 98 }, 2);
        var scale = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        var ramp = new LinearGradientBrush { StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative) };
        for (int i = 0; i < 256; i++) ramp.GradientStops.Add(new GradientStop(Color.Parse(Inferno.Palette[i].ToString()), i / 255d));
        scale.Children.Add(Named(new Border { Background = ramp, Height = 12, CornerRadius = new(6) }, L("scale")));
        var (lo, hi) = vm.Range;
        var labels = new Grid();
        minimum = Label("", 13); labels.Children.Add(minimum);
        var end = maximum = Label("", 13); end.HorizontalAlignment = HorizontalAlignment.Right;
        labels.Children.Add(end); scale.Children.Add(labels);
        var iso = Named(new CheckBox { Content = L("iso"), IsChecked = vm.Contours, Foreground = Fg }, L("iso"));
        iso.IsCheckedChanged += (_, _) => { vm.Contours = iso.IsChecked == true; surface?.Repaint(); };
        scale.Children.Add(iso);
        Place(grid, scale, 3);
        footer.Content = Card(grid, 16);
        UpdateFrame();
    }

    // Shared with the window of imported solids.
    internal static void ShowTime(TextBlock label, double seconds, double end)
    {
        label.Text = end < 1e5 ? $"{seconds:F3} s" : $"{seconds:G8} s";
        label.FontSize = label.Text.Length > 10 ? 23 : 29;
    }
    internal static void Reading(TextBlock label, Curve curve)
    {
        label.Text = curve.Title + "  " + (curve.Now is double t ? $"{t:F1}°" : "—");
        label.Foreground = new SolidColorBrush(Color.Parse(curve.Color));
        label.TextTrimming = TextTrimming.CharacterEllipsis;
    }

    void Seek(double time) { vm.Show(time, true); UpdateFrame(); }

    TextBlock minimum = null!, maximum = null!;
    void UpdateFrame()
    {
        var f = vm.Frame;
        double seconds = f?.Time ?? 0;
        var flowKey = vm.Model.Options.Geometry switch { GeometryKind.Bar => vm.Model.BarAreaMm2.HasValue ? "input3d" : "input1d", GeometryKind.Cylinder => "inputCylinder", GeometryKind.Sphere or GeometryKind.Block => "input3d", _ => vm.Model.Points.Length == 0 ? "flow" : "edgeFlow" };
        scrub.IsVisible = !vm.Direct;
        ShowTime(time, seconds, vm.End);
        if (vm.Direct) time.Text = L("steady");
        status.Text = vm.Rewound ? presenting ? "" : L("rewound") : f?.Error != null ? L("failed") : f?.AtEnd == true ? L("finished") : f?.Steady == true ? L("steady") : f == null ? L(vm.Running ? "wait" : "initial") : !vm.Running ? L("paused") :
            string.Format(L(flowKey), f.Flux.Sum(x => Math.Max(0, x)) / (vm.Model.Options.Geometry == GeometryKind.Plate ? 1000 : 1));
        var limits = vm.Range;
        minimum.Text = $"{limits.Min:G5} °C"; maximum.Text = $"{limits.Max:G5} °C";
        if (vm.Direct && f?.Steady == true) status.Text = $"{f.Temperature.Length:N0} {L("nodes")}";
        if (f?.Grid is { } gridData && vm.Running) status.Text = gridData.Unbounded ? L("unbounded") : $"{f.Balance.GetValueOrDefault("Stored"):G5} W · {L("stored")}";
        if (f?.OutsideRange == true) status.Text = L("rangeWarning");
        if(vm.Model.Physics?.Nonlinear==true)status.Text+=$" · {L("nonlinear5")} · {f?.Iterations??0} {L("iterations5")}";
        if (f?.Error != null) status.Text = f.Error;
        UpdateRates();
        // A finished run can only start again.
        stop.IsVisible = vm.HasSession && vm.Live?.Finished != true;
        ToolTip.SetTip(status, f?.Error ?? (f == null ? "" : $"Δt = {f.Dt:G6} s · {f.Rate:G4} K/s"));
        string title = L(vm.Running ? "pause" : vm.Live?.Finished == true ? "restart" : vm.HasSession ? "resume" : "run");
        if (vm.Direct)
        {
            title = L(vm.Running ? "stop" : "steady");
            primary.Width = 142;
            primary.Padding = new Thickness(5,9);
        }
        primary.Content = (vm.Running ? vm.Direct ? "■   " : "Ⅱ   " : "▶   ") + title; Named(primary, title);
        surface?.Repaint();
        var curves = vm.Model.Probes.Select((q, i) => new Curve(vm.Traces[i], vm.Model.ProbeColors[i], vm.ProbeTitle(i), vm.Temperature(q))).ToArray();
        for (int i = 0; i < readings.Length; i++) Reading(readings[i], curves[i]);
        scrub.Draw(curves, seconds, vm.End, limits, vm.CanRewind, recording != null ? CursorStyle.Film : presenting ? CursorStyle.Line :
            vm.CanRewind && !vm.Running ? CursorStyle.Handle : CursorStyle.None);
    }
}
