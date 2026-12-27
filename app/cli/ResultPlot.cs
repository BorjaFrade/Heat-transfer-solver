using System;
using System.Globalization;
using System.IO;
using System.Linq;
using ScottPlot;

internal static class ResultPlot
{
    static double Number(string s) => double.Parse(s, CultureInfo.InvariantCulture);

    public static void Save(string path)
    {
        if (!path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ||
            File.ReadLines(path).FirstOrDefault() != "time_s,x_m,y_m,z_m,temperature_c")
            throw new InvalidDataException("Expected a heat-solver-rs CSV.");

        // Infer the grid from the first frame. Rust writes x fastest.
        var first = File.ReadLines(path).Skip(1).TakeWhile(line => line.StartsWith("0,"))
            .Select(line => line.Split(',')).ToArray();
        if (first.Length == 0) throw new InvalidDataException("Missing initial field.");
        var axes = Enumerable.Range(1, 3).Select(i =>
            first.Select(row => Number(row[i]) * 100).Distinct().ToArray()).ToArray();
        int[] stride = [1, axes[0].Length, axes[0].Length * axes[1].Length];
        int[] active = Enumerable.Range(0, 3).Where(i => axes[i].Length > 1).ToArray();
        int count = File.ReadLines(path).Skip(1).Count();
        if (count % first.Length != 0 || first.Length != stride[2] * axes[2].Length)
            throw new InvalidDataException("Incomplete grid.");
        int last = count / first.Length - 1;
        using var plot = new Plot();
        int a = active.FirstOrDefault();
        plot.XLabel($"{"xyz"[a]} (cm)");
        var frames = File.ReadLines(path).Skip(1).Chunk(first.Length);
        if (active.Length <= 1)
        {
            int index = 0;
            var selected = Enumerable.Range(0, 5).Select(i => (int)Math.Round(last * (i / 4.0))).ToHashSet();
            foreach (var frame in frames)
            {
                if (!selected.Contains(index++)) continue;
                var values = frame.Select(line => Number(line.Split(',')[4])).ToArray();
                var curve = plot.Add.Scatter(axes[a], values);
                curve.LegendText = $"{frame[0].Split(',')[0]} s";
                curve.LineWidth = 3;
                curve.MarkerSize = values.Length > 30 ? 0 : 6;
            }
            plot.Title("Temperature profiles");
            plot.YLabel("Temperature (°C)");
            plot.ShowLegend(Alignment.UpperRight);
        }
        else
        {
            var frame = frames.Last();
            int b = active[1], c = 3 - a - b;
            int width = axes[a].Length, height = axes[b].Length;
            int slice = axes[c].Length / 2;
            var field = new double[height, width];
            for (int j = 0; j < height; j++)
            for (int i = 0; i < width; i++)
            {
                int p = i * stride[a] + j * stride[b] + slice * stride[c];
                field[height - 1 - j, i] = Number(frame[p].Split(',')[4]);
            }
            var heat = plot.Add.Heatmap(field);
            heat.Rectangle = new CoordinateRect(0, axes[a][0] * 2 * width, 0, axes[b][0] * 2 * height);
            heat.Colormap = new ScottPlot.Colormaps.Inferno();
            plot.Add.ColorBar(heat);
            plot.YLabel($"{"xyz"[b]} (cm)");
            plot.Title($"Temperature (°C) at {frame[0].Split(',')[0]} s   |   {"xyz"[c]} = {axes[c][slice]:G4} cm");
            plot.Axes.SquareUnits();
        }
        string output = Path.ChangeExtension(path, ".png");
        plot.SavePng(output, 1200, 720);
        Console.WriteLine(output);
    }
}
