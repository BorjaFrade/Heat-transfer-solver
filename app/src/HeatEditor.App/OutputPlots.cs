using Avalonia.Platform.Storage;
using SP = ScottPlot;

namespace HeatEditor.App;

public partial class EditorWindow
{
    Button ExportMenu()
    {
        var menu = new MenuFlyout();
        foreach (var key in new[] { "map", "traces" })
        {
            var item = Named(new MenuItem { Header = L(key) }, L(key));
            item.Click += async (_, _) => await Export(key);
            menu.Items.Add(item);
        }
        var button = Btn(L("export"), () => { }, "PNG ▾");
        button.Background = PanelColor;
        button.Flyout = menu;
        return button;
    }

    async Task Export(string key)
    {
        try
        {
            // Freeze the selected output before the file dialog yields to simulation updates.
            var bytes = RenderOutput(key);
            using var file = await StorageProvider.SaveFilePickerAsync(new()
            {
                Title = L("export"), SuggestedFileName = key + ".png", DefaultExtension = "png",
                FileTypeChoices = [new FilePickerFileType("PNG") { Patterns = ["*.png"], AppleUniformTypeIdentifiers = ["public.png"] }]
            });
            if (file == null) return;
            await using var stream = await file.OpenWriteAsync();
            if (stream.CanSeek) stream.SetLength(0);
            await stream.WriteAsync(bytes);
        }
        catch (Exception error) { await Report(error); }
    }

    byte[] RenderOutput(string key)
    {
        using var plot = new SP.Plot();
        plot.ScaleFactor = 1.65;
        var p = vm.Model;
        var (lo, hi) = vm.Range;
        double time = vm.Frame?.Time ?? 0;
        plot.Title($"{L(key)}   ·   {time:F2} s");
        if (key == "map")
        {
            // The first row is the top edge. Keep the editor's downward y labels.
            var field = new double[p.Ny, p.Nx];
            for (int j = 0; j < p.Ny; j++)
            for (int i = 0; i < p.Nx; i++)
                field[j, i] = vm.Temperature(new((i + .5) * p.Cell, (j + .5) * p.Cell)) ?? double.NaN;
            var heat = plot.Add.Heatmap(field);
            heat.Rectangle = new SP.CoordinateRect(0, p.Width, 0, p.Height);
            heat.Colormap = new SP.Colormaps.Inferno();
            heat.ManualRange = new SP.Range(lo, hi);
            heat.NaNCellColor = SP.Colors.White;
            var bar = plot.Add.ColorBar(heat);
            bar.Label = "°C";
            plot.Axes.Left.TickGenerator = new SP.TickGenerators.NumericAutomatic
            {
                LabelFormatter = y => y < 0 || y > p.Height ? "" : $"{p.Height - y:G5}"
            };
            plot.XLabel("x (mm)");
            plot.YLabel("y (mm)");
            plot.Axes.SetLimits(0, p.Width, 0, p.Height);
            plot.Axes.Bottom.TickGenerator = new SP.TickGenerators.NumericAutomatic
            {
                LabelFormatter = x => x < 0 || x > p.Width ? "" : $"{x:G5}"
            };
            plot.Axes.SquareUnits();
            plot.HideGrid();
        }
        else
        {
            for (int i = 0; i < 2; i++)
            {
                var history = vm.Traces[i].ToArray();
                if (history.Length == 0 && vm.Temperature(p.Probes[i]) is double value)
                    history = [(time, value)];
                if (history.Length == 0) continue;
                var curve = plot.Add.Scatter(history.Select(q => q.Time).ToArray(), history.Select(q => q.Value).ToArray());
                curve.LegendText = $"{L("probe")} {"AB"[i]} · {history[^1].Value:F1} °C";
                curve.LineWidth = 3;
                curve.MarkerSize = history.Length == 1 ? 9 : 0;
                curve.Color = SP.Color.FromHex(i == 0 ? "B02A5F" : "35294B");
                if (i == 1) curve.LinePattern = SP.LinePattern.Dashed;
            }
            plot.XLabel(L("seconds"));
            plot.YLabel(L("heat") + " (°C)");
            plot.Axes.SetLimits(0, time > 0 ? time : 1, lo - .05 * (hi - lo), hi + .05 * (hi - lo));
            plot.ShowLegend(SP.Alignment.UpperLeft);
        }
        return plot.GetImageBytes(1600, 900, SP.ImageFormat.Png);
    }
}
