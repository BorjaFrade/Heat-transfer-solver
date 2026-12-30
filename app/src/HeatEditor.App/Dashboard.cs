using Avalonia.Layout;
using ScottPlot.Avalonia;
using SP = ScottPlot;

namespace HeatEditor.App;

public partial class EditorWindow
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(34) };
    readonly AvaPlot chart = Named(new AvaPlot(), L("chart"));
    readonly TextBlock time = Named(Label("", 29, true), L("time")), status = Named(Label("", 13), L("status"));
    TextBlock[] readings = [];
    readonly StackPanel values = new() { Spacing = 2 };
    Button primary = null!;
    static SP.Color PlotColor(SolidColorBrush brush) => new SP.Color(brush.Color.R, brush.Color.G, brush.Color.B);

    partial void Dashboard(Button run)
    {
        primary = run;
        var grid = new Grid { ColumnDefinitions = new(vm.Direct ? "190,0,*,230" : $"190,*,{(vm.Model.ProbeNames.Any(n => n.Length > 5) ? 126 : 86)},230"), ColumnSpacing = 12 };
        if (scrub.Parent is Grid old)
        {
            old.Children.Remove(scrub); ((ScrollViewer)values.Parent!).Content = null;
            ((StackPanel)time.Parent!).Children.Clear();
        }
        status.TextWrapping = TextWrapping.Wrap;
        status.Foreground = Soft; time.Foreground = Fg;
        Place(grid, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { time, status } }, 0);
        chart.IsHitTestVisible = false;
        var plot = chart.Plot;
        plot.FigureBackground.Color = plot.DataBackground.Color = PlotColor(PanelColor);
        plot.Axes.Color(PlotColor(Soft));
        plot.Grid.MajorLineColor = PlotColor(Line);
        plot.Axes.Top.IsVisible = false; plot.Axes.Right.IsVisible = false;
        plot.Axes.Bottom.TickLabelStyle.FontSize = 12;
        plot.Axes.Left.TickLabelStyle.FontSize = 12;
        plot.Axes.Bottom.TickGenerator = new SP.TickGenerators.NumericAutomatic { LabelFormatter = x => $"{x:G3} s" };
        plot.Axes.Left.TickGenerator = new SP.TickGenerators.NumericAutomatic { LabelFormatter = x => $"{x:G3}°" };
        scrub.Child = chart; ToolTip.SetTip(scrub, L("scrub"));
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

    TextBlock minimum = null!, maximum = null!;
    void UpdateFrame()
    {
        var f = vm.Frame;
        double seconds = f?.Time ?? 0;
        var flowKey = vm.Model.Options.Geometry switch { GeometryKind.Bar => vm.Model.BarAreaMm2.HasValue ? "input3d" : "input1d", GeometryKind.Cylinder => "inputCylinder", GeometryKind.Sphere or GeometryKind.Block => "input3d", _ => vm.Model.Points.Length == 0 ? "flow" : "edgeFlow" };
        chart.IsVisible = !vm.Direct;
        time.Text = vm.Direct ? L("steady") : vm.End < 1e5 ? $"{seconds:F3} s" : $"{seconds:G8} s";
        time.FontSize = time.Text.Length > 10 ? 23 : 29;
        status.Text = vm.Rewound ? presenting ? "" : L("rewound") : f?.Error != null ? L("failed") : f?.AtEnd == true ? L("finished") : f?.Steady == true ? L("steady") : f == null ? L(vm.Running ? "wait" : "initial") : !vm.Running ? L("paused") :
            string.Format(L(flowKey), f.Flux.Sum(x => Math.Max(0, x)) / (vm.Model.Options.Geometry == GeometryKind.Plate ? 1000 : 1));
        var limits = vm.Range;
        minimum.Text = $"{limits.Min:G5} °C"; maximum.Text = $"{limits.Max:G5} °C";
        if (vm.Direct && f?.Steady == true) status.Text = $"{f.Temperature.Length:N0} {L("nodes")}";
        if (f?.Grid is { } gridData && vm.Running) status.Text = gridData.Unbounded ? L("unbounded") : $"{f.Balance.GetValueOrDefault("Stored"):G5} W · {L("stored")}";
        if (f?.OutsideRange == true) status.Text = L("rangeWarning");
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
        var plot = chart.Plot;
        plot.Clear();
        var (low, high) = vm.Range;

        for (int i = 0; i < readings.Length; i++)
        {
            var series = vm.Traces[i];
            var color = new SolidColorBrush(Color.Parse(vm.Model.ProbeColors[i]));
            if (series.Count > 0)
            {
                var curve = plot.Add.Scatter(series.Select(q => q.Time).ToArray(), series.Select(q => q.Value).ToArray());
                curve.Color = PlotColor(color); curve.LineWidth = 2.3f; curve.MarkerSize = series.Count == 1 ? 5 : 0;
                if (i % 2 == 1) curve.LinePattern = SP.LinePattern.Dashed;
                // A past instant fades the part of the curve that comes later.
                if (vm.Rewound) curve.Color = curve.Color.WithAlpha(recording == null ? .3 : 0);
                if (vm.Rewound && vm.Temperature(vm.Model.Probes[i]) is double now)
                {
                    var past = series.TakeWhile(q => q.Time < seconds).Append((Time: seconds, Value: now)).ToArray();
                    var line = plot.Add.Scatter(past.Select(q => q.Time).ToArray(), past.Select(q => q.Value).ToArray());
                    line.Color = PlotColor(color); line.LineWidth = 2.3f; line.MarkerSize = 0; line.LinePattern = curve.LinePattern;
                }
            }
            var value = vm.Temperature(vm.Model.Probes[i]);
            readings[i].Text = (vm.Model.ProbeNames[i] + "  ") + (value is double t ? $"{t:F1}°" : "—");
            readings[i].Foreground = color;
            readings[i].TextTrimming = TextTrimming.CharacterEllipsis;
        }
        DrawCursor(seconds, high + (high - low) * .08);
        plot.Axes.SetLimits(0, ChartEnd * (vm.End > 0 ? vm.End : 1), low - (high - low) * .11, high + (high - low) * .14);
        chart.Refresh();
    }
}
