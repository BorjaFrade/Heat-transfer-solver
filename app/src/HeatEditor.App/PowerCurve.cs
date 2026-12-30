using System.Globalization;

namespace HeatEditor.App;

/// Small drawing of a variable heat source, with its time and power range.
sealed class PowerCurve : Control
{
    readonly double[] times, values;
    readonly double low, high;
    readonly string units;

    public PowerCurve(Source source, string units)
    {
        this.units = units; Height = 84;
        double span = source.Variation!.Span;
        // Add both sides of every jump of a table, which a regular grid misses.
        var corners = (source.Variation.Points ?? []).SelectMany(r => new[] { r[0] * (1 - 1e-9), r[0] });
        times = Enumerable.Range(0, 601).Select(i => span * i / 600).Concat(corners).Where(t => t <= span).Order().ToArray();
        values = source.Variation.Sample(source.Power, times);
        low = Math.Min(0, values.Min()); high = Math.Max(0, values.Max());
        if (high == low) high = low + 1;
    }

    public override void Render(DrawingContext g)
    {
        double w = Bounds.Width, bottom = Bounds.Height - 16;
        FormattedText Text(string s) => new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default), 10, Soft);
        double Y(double v) => 15 + (bottom - 17) * (high - v) / (high - low);
        g.DrawText(Text($"{high:G4} {units}"), new(0, 0));
        g.DrawLine(new Pen(Line), new(0, Y(0)), new(w, Y(0)));
        var curve = new StreamGeometry();
        using (var pen = curve.Open())
        {
            for (int i = 0; i < times.Length; i++)
            {
                var q = new Point(w * times[i] / times[^1], Y(values[i]));
                if (i == 0) pen.BeginFigure(q, false); else pen.LineTo(q);
            }
            pen.EndFigure(false);
        }
        g.DrawGeometry(null, new Pen(Accent, 1.8), curve);
        var end = Text($"{times[^1]:G4} s");
        g.DrawText(Text("0 s"), new(0, bottom + 2));
        g.DrawText(end, new(w - end.Width, bottom + 2));
    }
}
