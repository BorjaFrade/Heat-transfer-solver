using Avalonia.Layout;

namespace HeatEditor.App;

// The cursor of the chart moves the screen through the instants that were
// kept while the simulation ran.
public partial class EditorWindow
{
    readonly Border scrub = Named(new Border { Background = Brushes.Transparent, Focusable = true, Name = "scrub" }, L("scrub"));

    // Room at the right of the chart for the handle at the last instant.
    const double ChartEnd = 1.01;

    static Avalonia.Controls.Shapes.Path Glyph(string data) => new()
    {
        Data = Geometry.Parse(data), Width = 24, Height = 24, Stroke = Fg, StrokeThickness = 1.8, Fill = Brushes.Transparent
    };
    static Button IconButton(string key, string path, Action action)
    {
        var b = Btn(L(key), action, Glyph(path));
        b.Name = key; b.Padding = new(5); b.Width = b.Height = 36; b.Background = Brushes.Transparent;
        return b;
    }

    void ConnectCursor()
    {
        void Drag(PointerEventArgs e)
        {
            if (!vm.CanRewind) return;
            var last = chart.Plot.LastRender;
            double x = e.GetPosition(chart).X * chart.DisplayScale;
            if (last.DataRect.Width > 0) Seek(vm.End * Math.Clamp(ChartEnd * (x - last.DataRect.Left) / last.DataRect.Width, 0, 1));
        }
        scrub.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(scrub).Properties.IsLeftButtonPressed) return;
            scrub.Focus(); e.Pointer.Capture(scrub); Drag(e); e.Handled = true;
        };
        scrub.PointerMoved += (_, e) => { if (e.Pointer.Captured == scrub) Drag(e); };
        scrub.PointerReleased += (_, e) => e.Pointer.Capture(null);
        scrub.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Left or Key.Right or Key.Home or Key.End) || !vm.CanRewind) return;
            Seek(e.Key == Key.Home ? 0 : e.Key == Key.End ? vm.End : vm.Neighbour(e.Key == Key.Right));
            e.Handled = true;
        };
    }

    void Seek(double time)
    {
        vm.Show(time, true);
        UpdateFrame();
    }

    void DrawCursor(double seconds, double top)
    {
        bool active = vm.CanRewind && !vm.Running;
        scrub.Cursor = vm.CanRewind ? new Cursor(StandardCursorType.SizeWestEast) : null;
        if (!active || presenting && !vm.Rewound) return;
        var line = chart.Plot.Add.VerticalLine(seconds);
        line.Color = PlotColor(Fg); line.LineWidth = 1.6f;
        if (presenting) return;
        var handle = chart.Plot.Add.Marker(seconds, top);
        handle.Color = PlotColor(Fg); handle.Size = 11; handle.Shape = ScottPlot.MarkerShape.FilledCircle;
    }
}
