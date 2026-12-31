using System.Runtime.InteropServices;

namespace HeatEditor.App;

/// How the run on screen was calculated.
sealed record RunStats(double Seconds, int Steps, int Unknowns);

/// Everything the report shows, gathered by repeating the run step by step.
sealed record ReportData
{
    public required Plate Plate { get; init; }
    public required bool Direct { get; init; }
    public required Frame Final { get; init; }
    public required Frame[] Moments { get; init; }
    public required List<(double Time, double[] Probes, double Max, double Min)> Rows { get; init; }
    /// Energy in J that entered through each port. Negative values left the part.
    public required Dictionary<string, double> Energy { get; init; }
    public required Dictionary<string, double> Largest { get; init; }
    public int Steps { get; init; }
    public int Nodes { get; init; }
    public double ShortestStep { get; init; }
    public double LongestStep { get; init; }
    public int Iterations { get; init; }
    public bool OutsideRange { get; init; }
    public (double Value, double Time, Position At) Hottest { get; init; }
    public (double Value, double Time, Position At) Coldest { get; init; }
    public string Title { get; init; } = "";
    public string Author { get; init; } = "";
    public string Notes { get; init; } = "";
    public RunStats? Stats { get; init; }
    public DateTime Date { get; init; } = DateTime.Now;
    /// Picture of an imported solid, taken from its window.
    public SkiaSharp.SKBitmap? Picture { get; init; }
    /// Layer of a block to draw, or -1 for the middle one.
    public int Layer { get; init; } = -1;

    public static string Machine => $"{RuntimeInformation.OSDescription.Trim()}, {RuntimeInformation.ProcessArchitecture}, {Environment.ProcessorCount} threads";
    public static string Version => typeof(ReportData).Assembly.GetName().Version?.ToString(3) ?? "";
    // The pictures follow the run from its first moments to the end.
    static readonly double[] Fractions = [.05, .2, .5];

    public static ReportData Collect(Plate p, double until, bool direct, Action<double>? report, CancellationToken cancel)
    {
        var rows = new List<(double, double[], double, double)>();
        var energy = new Dictionary<string, double>(); var largest = new Dictionary<string, double>();
        var moments = new List<Frame>();
        (int Index, Position At)[]? nodes = null;
        (double, double, Position) hot = (double.NegativeInfinity, 0, default), cold = (double.PositiveInfinity, 0, default);
        double shortest = double.PositiveInfinity, longest = 0, last = 0;
        int steps = 0, iterations = 0; bool outside = false;
        Frame? final = null;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var f in Replay.Steps(p, until, direct, cancel))
        {
            nodes ??= RawData.Nodes(p, f.Grid).ToArray();
            (double Value, int I) max = (double.NegativeInfinity, 0), min = (double.PositiveInfinity, 0);
            for (int i = 0; i < nodes.Length; i++)
            {
                double t = f.Temperature[nodes[i].Index];
                if (t > max.Value) max = (t, i);
                if (t < min.Value) min = (t, i);
            }
            // A change too small to see keeps the instant of an extreme.
            if (max.Value > hot.Item1 + .005) hot = (max.Value, f.Time, nodes[max.I].At);
            if (min.Value < cold.Item1 - .005) cold = (min.Value, f.Time, nodes[min.I].At);
            rows.Add((f.Time, p.Probes.Select(q => Export.Probe(p, f, q)).ToArray(), max.Value, min.Value));
            if (f.Time > 0 || direct)
            {
                double h = f.Time - last;
                if (!direct) { steps++; shortest = Math.Min(shortest, h); longest = Math.Max(longest, h); }
                foreach (var (port, q) in f.Balance)
                {
                    energy[port] = energy.GetValueOrDefault(port) + q * h;
                    if (Math.Abs(q) >= Math.Abs(largest.GetValueOrDefault(port))) largest[port] = q;
                }
            }
            iterations = Math.Max(iterations, f.Iterations); outside |= f.OutsideRange;
            if (moments.Count < Fractions.Length && !direct && f.Time > 0 && f.Time >= Fractions[moments.Count] * until) moments.Add(f);
            last = f.Time; final = f;
            if (clock.ElapsedMilliseconds > 100) { report?.Invoke(until > 0 ? Math.Min(1, f.Time / until) : 0); clock.Restart(); }
        }
        if (!direct && moments.LastOrDefault()?.Time < final!.Time) moments.Add(final);
        return new()
        {
            Plate = p, Direct = direct, Final = final!, Moments = moments.DistinctBy(f => f.Time).ToArray(), Rows = rows, Energy = energy, Largest = largest,
            Steps = steps, Nodes = nodes!.Length, ShortestStep = shortest, LongestStep = longest, Iterations = iterations, OutsideRange = outside,
            Hottest = hot, Coldest = cold
        };
    }
}
