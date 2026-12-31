using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace HeatEditor.Core;

/// Repeats a run and hands over every step. The solver is deterministic, so
/// this gives the same steps as the first time without keeping them in memory.
public static class Replay
{
    /// Frames from time zero to `until`, or the single frame of a steady solution.
    public static IEnumerable<Frame> Steps(Plate p, double until, bool direct, CancellationToken cancel = default)
    {
        if (direct) { yield return Equilibrium.Solve(p, cancel); yield break; }
        using var solver = ThermalSolver.Create(p, cancel);
        yield return solver.Snapshot() with { Steady = false, AtEnd = false };
        while (!solver.Finished && solver.Time < until)
        {
            cancel.ThrowIfCancellationRequested();
            solver.Step();
            yield return solver.Snapshot();
        }
    }
}

public enum RawFormat { Csv, Json }

/// Writes the temperatures of every step as plain numbers.
public sealed class RawData(Plate p)
{
    /// Also writes each node, not only the probes.
    public bool AllNodes { get; init; }
    /// Keeps one of every `Every` steps, plus the first and the last.
    public int Every { get; init; } = 1;
    public RawFormat Format { get; init; }

    /// Bytes per number, for the size shown before writing.
    public const int NumberSize = 19;
    public static readonly string[] Files = ["case.json", "steps.csv", "nodes.csv", "elements.csv", "temperatures.csv"];

    static string Text(double v) => double.IsFinite(v) ? v.ToString("R", CultureInfo.InvariantCulture) : "";
    static string Quote(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";

    /// Unknowns that lie in a solid material: index in the field and position in mm.
    public static IEnumerable<(int Index, Position At)> Nodes(Plate p, GridData? grid)
    {
        if (grid is { } g)
        {
            var solid = new bool[g.Points.Length];
            for (int z = 0; z < p.Nz; z++)
            {
                Array.Clear(solid);
                foreach (var t in g.Triangles) if (g.MaterialAt(t, z) >= 0) solid[t[0]] = solid[t[1]] = solid[t[2]] = true;
                for (int i = 0; i < solid.Length; i++)
                    if (solid[i]) yield return (z * solid.Length + i, new(g.Points[i][0] * 1000, g.Points[i][1] * 1000, p.Nz > 1 || p.Options.Geometry == GeometryKind.Block ? (z + .5) * p.Dz : 0));
            }
            yield break;
        }
        for (int i = 0; i < p.Count; i++)
        {
            var q = p.Center(i);
            if (p.Imported != null ? p.Imported.Grid.Cells[i] >= 0 : p.Solid(q)) yield return (i, p.Imported != null || !p.Radial ? q : q with { X = q.X + p.Options.InnerRadius });
        }
    }

    /// Writes a folder of CSV files or one JSON file. Returns the number of steps written.
    public int Write(string path, double until, bool direct, Action<double>? report = null, CancellationToken cancel = default)
    {
        if (Every < 1) throw new InvalidDataException("Keep one of every 1 or more steps.");
        using var steps = Replay.Steps(p, until, direct, cancel).GetEnumerator();
        if (!steps.MoveNext()) return 0;
        var first = steps.Current;
        var nodes = Nodes(p, first.Grid).ToArray();
        using IWriter output = Format == RawFormat.Csv ? new Table(path, p, first, AllNodes ? nodes : null) : new Document(path, p, first, AllNodes ? nodes : null);
        var clock = Stopwatch.StartNew();
        int index = 0, written = 0;
        for (var frame = first; ; index++)
        {
            cancel.ThrowIfCancellationRequested();
            bool more = steps.MoveNext();
            if (index % Every == 0 || !more) { output.Add(index, frame, Summary(frame, nodes), p.Probes.Select(q => Export.Probe(p, frame, q)).ToArray()); written++; }
            if (!more) break;
            if (clock.ElapsedMilliseconds > 100) { report?.Invoke(until > 0 ? Math.Min(1, frame.Time / until) : 0); clock.Restart(); }
            frame = steps.Current;
        }
        report?.Invoke(1);
        return written;
    }
    static (double Max, double Min) Summary(Frame f, (int Index, Position At)[] nodes)
    {
        double max = double.NegativeInfinity, min = double.PositiveInfinity;
        foreach (var (i, _) in nodes) { max = Math.Max(max, f.Temperature[i]); min = Math.Min(min, f.Temperature[i]); }
        return (max, min);
    }

    interface IWriter : IDisposable { void Add(int step, Frame f, (double Max, double Min) range, double[] probes); }

    // A heat flow can start in the middle of a run, so the columns of steps.csv
    // are known at the end. Its rows are short enough to wait in memory.
    sealed class Table : IWriter
    {
        readonly string steps;
        readonly StreamWriter? field;
        readonly (int Index, Position At)[]? nodes;
        readonly Plate plate;
        readonly List<(int Step, Frame Frame, (double Max, double Min) Range, double[] Probes)> rows = [];
        public Table(string folder, Plate p, Frame first, (int Index, Position At)[]? nodes)
        {
            plate = p; this.nodes = nodes;
            Directory.CreateDirectory(folder);
            string Name(int i) => Path.Combine(folder, Files[i]);
            File.WriteAllText(Name(0), CaseFile.Write(p));
            steps = Name(1);
            if (nodes == null) return;
            using (var w = new StreamWriter(Name(2)))
            {
                w.WriteLine($"Node,{(p.Radial ? "Radius" : "X")} [mm],Y [mm],Z [mm],Material");
                foreach (var (i, q) in nodes) w.WriteLine($"{i},{Text(q.X)},{Text(q.Y)},{Text(q.Z)},{Quote(MaterialAt(p, first.Grid, i, q))}");
            }
            if (first.Grid is { } g)
            {
                using var w = new StreamWriter(Name(3));
                w.WriteLine("Node 1,Node 2,Node 3,Layer,Material");
                foreach (var (t, z, m) in Elements(p, g)) w.WriteLine($"{t[0] + z * g.Points.Length},{t[1] + z * g.Points.Length},{t[2] + z * g.Points.Length},{z + 1},{Quote(p.Spec(m).Name)}");
            }
            field = new(Name(4));
            field.Write("Step,Time [s]");
            foreach (var (i, _) in nodes) field.Write($",{i}");
            field.WriteLine();
        }
        public void Add(int step, Frame f, (double Max, double Min) range, double[] probes)
        {
            if (field != null)
            {
                field.Write($"{step},{Text(f.Time)}");
                foreach (var (i, _) in nodes!) { field.Write(','); field.Write(Text(f.Temperature[i])); }
                field.WriteLine();
            }
            rows.Add((step, f with { Temperature = [] }, range, probes));
        }
        public void Dispose()
        {
            field?.Dispose();
            var ports = rows.SelectMany(r => r.Frame.Balance.Keys).Distinct().ToArray();
            using var w = new StreamWriter(steps);
            w.Write("Step,Time [s],Step size [s],Maximum [°C],Minimum [°C]");
            foreach (var name in plate.ProbeNames.Take(plate.Probes.Length)) w.Write("," + Quote(name + " [°C]"));
            foreach (var port in ports) w.Write("," + Quote(plate.PortTitle(port) + " [W]"));
            w.WriteLine();
            foreach (var (step, f, range, probes) in rows)
            {
                w.Write($"{step},{Text(f.Time)},{(f.Time > 0 ? Text(f.Dt) : "")},{Text(range.Max)},{Text(range.Min)}");
                foreach (var t in probes) w.Write("," + Text(t));
                foreach (var port in ports) w.Write("," + (f.Balance.TryGetValue(port, out var q) ? Text(q) : ""));
                w.WriteLine();
            }
        }
    }

    sealed class Document : IWriter
    {
        readonly FileStream file;
        readonly Utf8JsonWriter json;
        readonly (int Index, Position At)[]? nodes;
        readonly Plate plate;
        public Document(string path, Plate p, Frame first, (int Index, Position At)[]? nodes)
        {
            plate = p; this.nodes = nodes;
            file = File.Create(path); json = new(file, new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            json.WriteStartObject();
            json.WriteString("format", "HeatSim data"); json.WriteNumber("version", 1);
            json.WriteStartObject("units");
            foreach (var (k, v) in new[] { ("time", "s"), ("temperature", "°C"), ("position", "mm"), ("rate", "W") }) json.WriteString(k, v);
            json.WriteEndObject();
            json.WritePropertyName("case"); json.WriteRawValue(CaseFile.Write(p));
            json.WriteStartArray("probes");
            for (int i = 0; i < p.Probes.Length; i++)
            {
                json.WriteStartObject(); json.WriteString("name", p.ProbeNames[i]); json.WritePropertyName("at"); Point(p.Probes[i]); json.WriteEndObject();
            }
            json.WriteEndArray();
            if (nodes != null)
            {
                json.WriteStartArray("nodes");
                foreach (var (i, q) in nodes)
                {
                    json.WriteStartObject(); json.WriteNumber("id", i); json.WritePropertyName("at"); Point(q);
                    json.WriteString("material", MaterialAt(p, first.Grid, i, q)); json.WriteEndObject();
                }
                json.WriteEndArray();
                if (first.Grid is { } g)
                {
                    json.WriteStartArray("elements");
                    foreach (var (t, z, _) in Elements(p, g))
                    {
                        json.WriteStartArray(); for (int j = 0; j < 3; j++) json.WriteNumberValue(t[j] + z * g.Points.Length); json.WriteEndArray();
                    }
                    json.WriteEndArray();
                }
            }
            json.WriteStartArray("steps");
        }
        void Point(Position q) { json.WriteStartArray(); json.WriteNumberValue(q.X); json.WriteNumberValue(q.Y); json.WriteNumberValue(q.Z); json.WriteEndArray(); }
        void Values(string name, IEnumerable<double> values)
        {
            json.WriteStartArray(name);
            foreach (var v in values) if (double.IsFinite(v)) json.WriteNumberValue(v); else json.WriteNullValue();
            json.WriteEndArray();
        }
        public void Add(int step, Frame f, (double Max, double Min) range, double[] probes)
        {
            json.WriteStartObject();
            json.WriteNumber("step", step); json.WriteNumber("time", f.Time);
            json.WriteNumber("maximum", range.Max); json.WriteNumber("minimum", range.Min);
            Values("probes", probes);
            json.WriteStartObject("balance"); foreach (var (port, q) in f.Balance) json.WriteNumber(plate.PortTitle(port), q); json.WriteEndObject();
            if (nodes != null) Values("temperatures", nodes.Select(n => f.Temperature[n.Index]));
            json.WriteEndObject();
            if (json.BytesPending > 1 << 20) json.Flush();
        }
        public void Dispose()
        {
            json.WriteEndArray(); json.WriteEndObject(); json.Dispose(); file.Dispose();
        }
    }

    static IEnumerable<(int[] Nodes, int Layer, Material Material)> Elements(Plate p, GridData g)
    {
        for (int z = 0; z < p.Nz; z++)
            foreach (var t in g.Triangles)
                if (g.MaterialAt(t, z) is var m && m >= 0) yield return (t, z, (Material)m);
    }
    // A node shared by two materials belongs to the one drawn on top.
    static string MaterialAt(Plate p, GridData? g, int index, Position q)
    {
        var m = g == null ? p.At(p.Radial ? q.X - p.Options.InnerRadius : q.X, q.Y, q.Z) : p.At(q.X, q.Y, q.Z);
        if (m == Material.Void && g != null)
        {
            // On the rim of a hole or of the outline, take any element around it.
            int layer = index / g.Points.Length, node = index % g.Points.Length;
            var t = g.Triangles.First(t => (t[0] == node || t[1] == node || t[2] == node) && g.MaterialAt(t, layer) >= 0);
            m = (Material)g.MaterialAt(t, layer);
        }
        return p.Spec(m).Name;
    }
}
