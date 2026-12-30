using Avalonia.Platform.Storage;
using DataExport = HeatEditor.Core.Export;
using SP = ScottPlot;

namespace HeatEditor.App;

public partial class EditorWindow
{
    Button ExportMenu()
    {
        var menu = new MenuFlyout();
        foreach (var key in new[] { "map", "traces" })
        {
            var title = L(key == "map" && vm.Model.OneDimensional ? "profile" : key);
            var item = Named(new MenuItem { Header = title }, title);
            item.IsEnabled = key != "traces" || vm.Model.Probes.Length > 0;
            item.Click += async (_, _) => await Export(key);
            menu.Items.Add(item);
        }
        foreach (var key in new[] { "fieldCsv", "probeCsv", "vtkSeries", "mdReport" })
        {
            if (key == "vtkSeries" && vm.Model.OneDimensional) continue;
            if (key == "probeCsv" && vm.Model.Probes.Length == 0) continue;
            var item = new MenuItem { Header = L(key) };
            item.Click += async (_, _) => await ExportData(key);
            menu.Items.Add(item);
        }
        var button = Btn(L("export"), () => { }, L("export")+" ▾");
        button.Background = PanelColor;
        button.Flyout = menu;
        return button;
    }

    async Task ExportData(string key)
    {
        try
        {
            if (vm.Frame is not { Error:null } f) { await Message(L("export"),L("runFirst")); return; }
            var p=vm.Model;
            // Histories cover the whole run. The field and report describe the screen.
            var live=vm.Live ?? f;
            var frames=vm.Retained(live);
            var traces=vm.Traces.Select(t=>t.ToArray()).ToArray();
            var folders=await StorageProvider.OpenFolderPickerAsync(new() { Title=L("export") });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is not string folder) return;
            var dir=Path.Combine(folder,"HeatSim-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
            await Task.Run(() =>
            {
                Directory.CreateDirectory(dir);
                string FileName(string name) => Path.Combine(dir,name);
                if (key=="vtkSeries") DataExport.Series(FileName("series.pvd"),p,frames);
                else if (key=="fieldCsv") DataExport.Field(FileName("field.csv"),p,f);
                else if (key=="mdReport") DataExport.Report(FileName("report.md"),p,f);
                else
                {
                    var columns=traces.Select(t=>t.ToDictionary(v=>v.Time,v=>v.Value)).ToArray();
                    var rows=columns.SelectMany(c=>c.Keys).Append(live.Time).Distinct().Order().Select(t=>
                        (t,p.Probes.Select((q,i)=>t==live.Time ? DataExport.Probe(p,live,q) : columns[i].GetValueOrDefault(t,double.NaN)).ToArray()));
                    DataExport.Probes(FileName("probes.csv"),p,rows);
                }
            });
            await Message(L("export"),dir);
        }
        catch (Exception e) { await Report(e); }
    }

    async Task Export(string key)
    {
        try
        {
            // Freeze the selected output before the file dialog yields to simulation updates.
            var bytes = RenderOutput(key);
            using var file = await StorageProvider.SaveFilePickerAsync(new()
            {
                Title = L("export"),
                SuggestedFileName = key + ".png",
                DefaultExtension = "png",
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
        double time = (key == "traces" ? vm.Live : vm.Frame)?.Time ?? 0;
        plot.Title($"{L(key == "map" && p.OneDimensional ? "profile" : key)}   ·   {time:G6} s");
        if (key == "map" && p.OneDimensional)
        {
            var centers = Enumerable.Range(0, p.Nx).Select(p.Center).ToArray();
            double offset = p.Radial ? p.Options.InnerRadius : 0;
            var curve = plot.Add.Scatter(centers.Select(q => q.X + offset).ToArray(), centers.Select(q => vm.Temperature(q) ?? double.NaN).ToArray());
            curve.Color = SP.Color.FromHex("B02A5F"); curve.LineWidth = 3; curve.MarkerSize = 4;
            plot.XLabel(p.Radial ? "r (mm)" : "x (mm)"); plot.YLabel(L("heat") + " (°C)");
            plot.Axes.SetLimits(offset, offset + p.Width, lo - .05 * (hi - lo), hi + .05 * (hi - lo));
            return plot.GetImageBytes(1600, 900, SP.ImageFormat.Png);
        }
        if (key == "map")
        {
            // The first row is the top edge. Keep the editor's downward y labels.
            int nx = Math.Max(1, (int)(800 * p.Width / Math.Max(p.Width, p.Height)));
            int ny = Math.Max(1, (int)(800 * p.Height / Math.Max(p.Width, p.Height)));
            var field = new double[ny, nx];
            for (int j = 0; j < ny; j++)
                for (int i = 0; i < nx; i++)
                    field[j, i] = vm.Temperature(new((i + .5) * p.Width / nx, (j + .5) * p.Height / ny, vm.SliceZ)) ?? double.NaN;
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
            plot.YLabel(p.OneDimensional ? "" : $"y (mm)  {SliceLabel(p)}");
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
            for (int i = 0; i < p.Probes.Length; i++)
            {
                var history = vm.Traces[i].ToArray();
                if (history.Length == 0 && vm.Temperature(p.Probes[i]) is double value)
                    history = [(time, value)];
                if (history.Length == 0) continue;
                var curve = plot.Add.Scatter(history.Select(q => q.Time).ToArray(), history.Select(q => q.Value).ToArray());
                curve.LegendText = $"{L("probe")} {p.ProbeNames[i]} · {history[^1].Value:F1} °C";
                curve.LineWidth = 3;
                curve.MarkerSize = history.Length == 1 ? 9 : 0;
                curve.Color = SP.Color.FromHex(p.ProbeColors[i][1..]);
                if (i % 2 == 1) curve.LinePattern = SP.LinePattern.Dashed;
            }
            plot.XLabel(L("seconds"));
            plot.YLabel(L("heat") + " (°C)");
            plot.Axes.SetLimits(0, time > 0 ? time : 1, lo - .05 * (hi - lo), hi + .05 * (hi - lo));
            plot.ShowLegend(SP.Alignment.UpperLeft);
        }
        return plot.GetImageBytes(1600, 900, SP.ImageFormat.Png);
    }
}
