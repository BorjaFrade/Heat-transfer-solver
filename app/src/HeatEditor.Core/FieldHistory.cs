namespace HeatEditor.Core;

// Keep complete displayed fields under a fixed memory budget. At capacity
// halve temporal resolution, preserving the initial sample and latest frame.
public sealed class FieldHistory
{
    const int Budget = 64 * 1024 * 1024;
    readonly List<(double Time, double[] Values)> fields = [];
    int stride = 1, sequence;
    (double Time, double[] Values)? latest;
    public Frame[] Frames(Frame current) => fields.Where(x => x.Time < current.Time)
        .Select(x => current with { Time = x.Time, Temperature = x.Values })
        .Append(current).ToArray();

    public void Clear() { fields.Clear(); latest = null; stride = 1; sequence = 0; }
    public void Add(double time, double[] values)
    {
        if (time <= 0 || time <= latest?.Time) return;
        latest = (time, values);
        int limit = Math.Min(2048, Budget / (values.Length * sizeof(double)));
        if (fields.Count >= limit)
        {
            int keep = 0;
            for (int j = 0; j < fields.Count; j += 2) fields[keep++] = fields[j];
            fields.RemoveRange(keep, fields.Count - keep);
            stride *= 2;
        }
        if (sequence++ % stride == 0) fields.Add((time, values));
    }
    public void Sample(int index, List<(double Time, double Value)> trace) => Sample(t => t[index], trace);
    public void Sample(Func<double[], double> sample, List<(double Time, double Value)> trace)
    {
        foreach (var f in fields) trace.Add((f.Time, sample(f.Values)));
        if (latest is { } end && (trace.Count == 0 || end.Time > trace[^1].Time))
            trace.Add((end.Time, sample(end.Values)));
    }
}
