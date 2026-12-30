namespace HeatEditor.Core;

// Keep complete displayed fields under a fixed memory budget. At capacity
// halve temporal resolution, preserving the initial sample and latest frame.
public sealed class FieldHistory
{
    const int Budget = 64 * 1024 * 1024;
    readonly List<(double Time, double[] Values, Frame? Frame)> fields = [];
    int stride = 1, sequence;
    (double Time, double[] Values, Frame? Frame)? latest;
    Frame? initial;
    public Frame[] Frames(Frame current) => fields.Where(x => x.Time < current.Time)
        .Select(x => current with { Time = x.Time, Temperature = x.Values })
        .Append(current).ToArray();

    public void Clear() { fields.Clear(); latest = null; initial = null; stride = 1; sequence = 0; }
    /// Keeps the balances of a frame with its field. The frame at time zero is
    /// only used by At.
    public void Add(Frame frame)
    {
        if (frame.Time == 0) initial = frame; else Add(frame.Time, frame.Temperature, frame);
    }

    /// Field at a past instant. `exact` returns the nearest one that was kept.
    /// Otherwise the temperatures are interpolated between its neighbours.
    public Frame? At(double time, bool exact)
    {
        Frame? before = initial, after = null;
        int lo = 0, hi = fields.Count;
        while (lo < hi) { int m = (lo + hi) / 2; if (fields[m].Time <= time) lo = m + 1; else hi = m; }
        if (lo > 0) before = fields[lo - 1].Frame;
        if (lo < fields.Count) after = fields[lo].Frame;
        else if (latest is { } end && end.Time > (before?.Time ?? -1)) after = end.Frame;
        if (before == null || after == null) return before ?? after;
        double f = Math.Clamp((time - before.Time) / (after.Time - before.Time), 0, 1);
        if (exact) return f < .5 ? before : after;
        if (f == 0) return before;
        if (f == 1) return after;
        double[] a = before.Temperature, b = after.Temperature, mix = new double[a.Length];
        for (int i = 0; i < mix.Length; i++) mix[i] = a[i] + f * (b[i] - a[i]);
        return before with { Time = time, Temperature = mix };
    }

    /// Time of the kept field before or after `time`.
    public double? Neighbour(double time, bool next) => next
        ? fields.Select(f => (double?)f.Time).FirstOrDefault(t => t > time) ?? latest?.Time
        : fields.Select(f => (double?)f.Time).LastOrDefault(t => t < time) ?? 0;

    public void Add(double time, double[] values, Frame? frame = null)
    {
        if (time <= 0 || time <= latest?.Time) return;
        latest = (time, values, frame);
        int limit = Math.Min(2048, Budget / (values.Length * sizeof(double)));
        if (fields.Count >= limit)
        {
            int keep = 0;
            for (int j = 0; j < fields.Count; j += 2) fields[keep++] = fields[j];
            fields.RemoveRange(keep, fields.Count - keep);
            stride *= 2;
        }
        if (sequence++ % stride == 0) fields.Add((time, values, frame));
    }
    public void Sample(int index, List<(double Time, double Value)> trace) => Sample(t => t[index], trace);
    public void Sample(Func<double[], double> sample, List<(double Time, double Value)> trace)
    {
        foreach (var f in fields) trace.Add((f.Time, sample(f.Values)));
        if (latest is { } end && (trace.Count == 0 || end.Time > trace[^1].Time))
            trace.Add((end.Time, sample(end.Values)));
    }
}
