using Avalonia.Layout;
using ScottPlot.Avalonia;
using SP = ScottPlot;

namespace HeatEditor.App;

/// One temperature history. `Now` is its value at the instant on screen.
sealed record Curve(IReadOnlyList<(double Time, double Value)> Points, string Color, string Title, double? Now);

/// Temperature against time. Dragging its cursor asks for an earlier instant.
sealed class TimeChart : Border
{
    readonly AvaPlot chart = Named(new AvaPlot { IsHitTestVisible = false }, L("chart"));

    // Room at the right of the chart for the handle at the last instant.
    const double Room = 1.01;
    double end;
    bool enabled;

    /// Receives the instant chosen with the cursor.
    public Action<double> Seek = _ => { };
    /// Kept instant after the one on screen (true) or before it.
    public Func<bool, double> Neighbour = _ => 0;

    public TimeChart()
    {
        Named(this, L("scrub")); Name = "scrub";
        ToolTip.SetTip(this, L("scrub"));
        Background = Brushes.Transparent; Focusable = true; Child = chart;
        var plot = chart.Plot;
        plot.Axes.Top.IsVisible = false;
        // The empty right axis leaves room for half of the last time label.
        plot.Axes.Right.TickGenerator = new SP.TickGenerators.EmptyTickGenerator();
        plot.Axes.Right.MinimumSize = 24;
        plot.Axes.Bottom.TickGenerator = new SP.TickGenerators.NumericAutomatic { LabelFormatter = x => (Math.Abs(x) is 0 or >= .001 and < 1e5 ? $"{x:0.####}" : $"{x:G3}") + " s" };
        plot.Axes.Left.TickGenerator = new SP.TickGenerators.NumericAutomatic { LabelFormatter = x => $"{x:G3}°" };
        Recolor();
    }

    static SP.Color PlotColor(SolidColorBrush brush) => new(brush.Color.R, brush.Color.G, brush.Color.B);
    public void Recolor()
    {
        var plot = chart.Plot;
        plot.FigureBackground.Color = plot.DataBackground.Color = PlotColor(PanelColor);
        plot.Axes.Color(PlotColor(Soft));
        plot.Axes.Right.FrameLineStyle.Width = 0;
        plot.Grid.MajorLineColor = PlotColor(Line);
        plot.Axes.Bottom.TickLabelStyle.FontSize = plot.Axes.Left.TickLabelStyle.FontSize = 12;
    }

    void Drag(PointerEventArgs e)
    {
        var last = chart.Plot.LastRender;
        double x = e.GetPosition(chart).X * chart.DisplayScale;
        if (enabled && last.DataRect.Width > 0) Seek(end * Math.Clamp(Room * (x - last.DataRect.Left) / last.DataRect.Width, 0, 1));
    }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus(); e.Pointer.Capture(this); Drag(e); e.Handled = true;
    }
    protected override void OnPointerMoved(PointerEventArgs e) { if (e.Pointer.Captured == this) Drag(e); }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) => e.Pointer.Capture(null);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right or Key.Home or Key.End) || !enabled) return;
        Seek(e.Key == Key.Home ? 0 : e.Key == Key.End ? end : Neighbour(e.Key == Key.Right));
        e.Handled = true;
    }

    public void Draw(IReadOnlyList<Curve> curves, double seconds, double last, (double Min, double Max) range, bool canSeek, CursorStyle style)
    {
        end = last; enabled = canSeek;
        Cursor = enabled ? new Cursor(StandardCursorType.SizeWestEast) : null;
        var plot = chart.Plot;
        plot.Clear();
        double low = range.Min, high = range.Max;
        bool past = seconds < last;
        for (int i = 0; i < curves.Count; i++)
        {
            var (series, hex, _, now) = curves[i];
            if (series.Count == 0) continue;
            var color = SP.Color.FromHex(hex.TrimStart('#'));
            var pattern = i % 2 == 1 ? SP.LinePattern.Dashed : SP.LinePattern.Solid;
            var line = plot.Add.Scatter(series.Select(q => q.Time).ToArray(), series.Select(q => q.Value).ToArray());
            line.Color = color; line.LineWidth = 2.3f; line.MarkerSize = series.Count == 1 ? 5 : 0; line.LinePattern = pattern;
            if (!past) continue;
            // An earlier instant fades the part of the curve that comes later.
            line.Color = color.WithAlpha(style == CursorStyle.Film ? 0 : .3);
            if (now is not double value) continue;
            var before = series.TakeWhile(q => q.Time < seconds).Append((Time: seconds, Value: value)).ToArray();
            line = plot.Add.Scatter(before.Select(q => q.Time).ToArray(), before.Select(q => q.Value).ToArray());
            line.Color = color; line.LineWidth = 2.3f; line.MarkerSize = 0; line.LinePattern = pattern;
        }
        if (style == CursorStyle.Handle || past && style != CursorStyle.None)
        {
            var line = plot.Add.VerticalLine(seconds);
            line.Color = PlotColor(Fg); line.LineWidth = 1.6f;
            if (style == CursorStyle.Handle)
            {
                var handle = plot.Add.Marker(seconds, high + (high - low) * .08);
                handle.Color = PlotColor(Fg); handle.Size = 11; handle.Shape = SP.MarkerShape.FilledCircle;
            }
        }
        plot.Axes.SetLimits(0, Room * (last > 0 ? last : 1), low - (high - low) * .11, high + (high - low) * .14);
        chart.Refresh();
    }
}

/// None while running, Handle to drag, Line in a picture and Film in a video.
enum CursorStyle { None, Handle, Line, Film }
