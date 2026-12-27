using Avalonia.Layout;
using ScottPlot.Avalonia;
using SP = ScottPlot;

namespace HeatEditor.App;

public partial class EditorWindow
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    readonly AvaPlot chart = Named(new AvaPlot(), L("chart"));
    readonly TextBlock time = Named(Label("", 29, true), L("time")), status = Named(Label("", 13), L("status"));
    readonly TextBlock[] readings = [Label("", 13, true), Label("", 13, true)];
    readonly Canvas values = new() { Width = 86, Height = 100 };
    Button primary = null!;
    static SP.Color PlotColor(SolidColorBrush brush) => new SP.Color(brush.Color.R, brush.Color.G, brush.Color.B);

    partial void Dashboard(Button run)
    {
        primary = run;
        var grid = new Grid { ColumnDefinitions = new("190,*,86,230"), ColumnSpacing = 12 };
        if (chart.Parent is Grid old)
        {
            old.Children.Remove(chart); old.Children.Remove(values);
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
        Place(grid, chart, 1);
        if (values.Children.Count == 0) foreach (var label in readings) values.Children.Add(label);
        Place(grid, values, 2);
        var scale = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        var ramp = new LinearGradientBrush { StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative) };
        for (int i = 0; i < 256; i++) ramp.GradientStops.Add(new GradientStop(Color.Parse(Inferno.Palette[i].ToString()), i / 255d));
        scale.Children.Add(Named(new Border { Background = ramp, Height = 12, CornerRadius = new(6) }, L("scale")));
        var (lo, hi) = vm.Range;
        var labels = new Grid();
        labels.Children.Add(Label($"{lo} °C", 13));
        var end = Label($"{hi} °C", 13); end.HorizontalAlignment = HorizontalAlignment.Right;
        labels.Children.Add(end); scale.Children.Add(labels);
        var iso = Named(new CheckBox { Content = L("iso"), IsChecked = vm.Contours, Foreground = Fg }, L("iso"));
        iso.IsCheckedChanged += (_, _) => { vm.Contours = iso.IsChecked == true; surface?.Repaint(); };
        scale.Children.Add(iso);
        Place(grid, scale, 3);
        footer.Content = Card(grid, 16);
        UpdateFrame();
    }

    void UpdateFrame()
    {
        var f = vm.Frame;
        double seconds = f?.Time ?? 0;
        time.Text = $"{seconds:F1} s";
        status.Text = f?.Steady == true ? L("steady") : f == null ? L("initial") : !vm.Running ? L("paused") :
            string.Format(L("flow"), f.Flux.Sum(x => Math.Max(0, x)) / 1000);
        string title = L(vm.Running ? "pause" : f?.Steady == true ? "restart" : seconds == 0 ? "run" : "resume");
        primary.Content = (vm.Running ? "Ⅱ   " : "▶   ") + title; Named(primary, title);
        surface?.Repaint();
        var plot = chart.Plot;
        plot.Clear();
        var (low, high) = vm.Range;
        double[] y = new double[2];
        for (int i = 0; i < 2; i++)
        {
            var series = vm.Traces[i];
            var color = i == 0 ? Accent : Fg;
            if (series.Count > 0)
            {
                var curve = plot.Add.Scatter(series.Select(q => q.Time).ToArray(), series.Select(q => q.Value).ToArray());
                curve.Color = PlotColor(color); curve.LineWidth = 2.3f; curve.MarkerSize = 0;
                if (i == 1) curve.LinePattern = SP.LinePattern.Dashed;
            }
            var value = vm.Temperature(vm.Model.Probes[i]);
            readings[i].Text = (i == 0 ? "A  " : "B  ") + (value is double t ? $"{t:F1}°" : "—");
            readings[i].Foreground = color;
            y[i] = 70 - 60 * ((value ?? low) - low) / (high - low);
        }
        if (Math.Abs(y[0] - y[1]) < 17)
        {
            int upper = y[0] < y[1] ? 0 : 1;
            y[upper] = Math.Clamp((y[0] + y[1]) / 2 - 9, 0, 63); y[1 - upper] = y[upper] + 18;
        }
        for (int i = 0; i < 2; i++) Canvas.SetTop(readings[i], y[i]);
        plot.Axes.SetLimits(0, seconds > 0 ? seconds : 1, low - (high - low) * .11, high + (high - low) * .14);
        chart.Refresh();
    }
}
