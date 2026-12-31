using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.Text.Json;

namespace HeatEditor.Core;

// A region of -1 covers all solid material. Line and point sources have no region.
public record Source(double Power, bool Total = true, int? Region = null, Position? A = null,
    Position? B = null, double From = 0, double? To = null)
{
    /// Constant when null.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Variation? Variation { get; init; }
}
public record Refinement(double Growth = .2, int Segments = 32, int Across = 3, double? Edge = null, double? Hole = null);
public partial record Plate
{
    public Source[] Sources { get; init; } = [];
    public Refinement Refinement { get; init; } = new();
    public double Snap { get; init; } = 1;
    public bool PerMetre { get; init; }
    public double Target => Options.Level == MeshLevel.Custom ? Cell : Math.Min(Width, Height) /
        (Options.Level == MeshLevel.Coarse ? 6 : Options.Level == MeshLevel.Fine ? 24 : 12);
    public Refinement Effective => Options.Level == MeshLevel.Custom ? Refinement :
        new(Segments: Options.Level == MeshLevel.Coarse ? 16 : Options.Level == MeshLevel.Fine ? 64 : 32);
}

public record GridData(double[][] Points, int[][] Triangles, Dictionary<int, double> Lengths,
    double Angle, double Min, double Max, int Merged, double Step, double? Limit, bool Unbounded)
{
    public int[]? SliceMaterials { get; internal set; }
    public int MaterialAt(int[] f,int z) => SliceMaterials==null ? f[3] : SliceMaterials[z*Triangles.Length+f[4]];
    public SideKey[] Keys { get; private set; } = [];
    readonly Dictionary<SideKey, int> tags = [];
    readonly Dictionary<(int, int), List<int[]>> buckets = [];
    double width, height;
    int cells;

    // Build the point-location index once on the worker. Moving a probe
    // and exporting a map both use these same triangle candidates.
    internal void Index(SideKey[] keys, Plate plate, CancellationToken token)
    {
        Keys = keys;
        for (int i = 0; i < keys.Length; i++) tags.Add(keys[i], i);
        width = plate.Width / 1000; height = plate.Height / 1000;
        cells = Math.Clamp((int)Math.Sqrt(Triangles.Length / 8), 1, 128);
        foreach (var f in Triangles)
        {
            token.ThrowIfCancellationRequested();
            var a = Points[f[0]]; var b = Points[f[1]]; var c = Points[f[2]];
            int left = Bin(Math.Min(a[0], Math.Min(b[0], c[0])), width);
            int right = Bin(Math.Max(a[0], Math.Max(b[0], c[0])), width);
            int top = Bin(Math.Min(a[1], Math.Min(b[1], c[1])), height);
            int bottom = Bin(Math.Max(a[1], Math.Max(b[1], c[1])), height);
            for (int j = top; j <= bottom; j++) for (int i = left; i <= right; i++)
            {
                if (!buckets.TryGetValue((i, j), out var list)) buckets[(i, j)] = list = [];
                list.Add(f);
            }
        }
    }
    // Round parts have one temperature per radius. Reading it from the nodes on
    // both sides of that radius avoids the flat facets of the triangles.
    (double Square, int Node)[]? rings;
    Position center;
    double hole, rim;
    internal void Round(Position middle, double inner, double outer)
    {
        center = middle; hole = inner; rim = outer;
        rings = Points.Select((p, i) => (Math.Pow(p[0] * 1000 - middle.X, 2) + Math.Pow(p[1] * 1000 - middle.Y, 2), i)).Order().ToArray();
    }
    Func<double[], double>? Radial(Position q, int offset)
    {
        double square = Math.Pow(q.X - center.X, 2) + Math.Pow(q.Y - center.Y, 2), near = 1e-9 * rim * rim;
        if (square > rim * rim + near || square < hole * hole - near) return null;
        int high = Array.FindIndex(rings!, n => n.Square >= square);
        if (high < 0) high = rings!.Length - 1;
        int low = Math.Max(0, high - 1);
        // Closer to the centre than any node, follow the parabola of the nearest ones.
        if (high == 0) high = Math.Max(0, Array.FindIndex(rings!, n => n.Square > 4 * rings![0].Square + near));
        var a = rings![low]; var b = rings[high];
        double t = b.Square - a.Square > near ? (square - a.Square) / (b.Square - a.Square) : 0;
        return field => field[offset + a.Node] + t * (field[offset + b.Node] - field[offset + a.Node]);
    }
    int Bin(double coordinate, double extent) => Math.Clamp((int)(cells * coordinate / extent), 0, cells - 1);
    public double Area(SideKey key, Plate p) => p.Spherical
        ? Lengths.ContainsKey(tags.GetValueOrDefault(key, -1)) ? 4 * Math.PI * Math.Pow(p.Region(key.Shape).W / 1000, 2) * p.Share(key) : 0
        : Lengths.GetValueOrDefault(tags.GetValueOrDefault(key, -1)) * p.ThicknessMm / 1000;
    public Func<double[], double>? Probe(Position q, int layer)
    {
        double x = q.X / 1000, y = q.Y / 1000;
        int offset = layer * Points.Length;
        if (rings != null) return Radial(q, offset);
        if (!buckets.TryGetValue((Bin(x, width), Bin(y, height)), out var candidates)) return null;
        foreach (var f in candidates)
        {
            if (MaterialAt(f,layer)<0) continue;
            var a = Points[f[0]]; var b = Points[f[1]]; var c = Points[f[2]];
            double det = (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0]);
            double u = ((x - a[0]) * (c[1] - a[1]) - (y - a[1]) * (c[0] - a[0])) / det;
            double v = ((b[0] - a[0]) * (y - a[1]) - (b[1] - a[1]) * (x - a[0])) / det;
            if (u >= -1e-8 && v >= -1e-8 && u + v <= 1.00000001)
                return t => (1 - u - v) * t[offset + f[0]] + u * t[offset + f[1]] + v * t[offset + f[2]];
        }
        return null;
    }
}

internal sealed class PlanarHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    const string Lib = "heat_solver_rs";
    public PlanarHandle() : base(true) { }
    internal sealed class Flag : SafeHandleZeroOrMinusOneIsInvalid
    {
        public Flag() : base(true) { }
        protected override bool ReleaseHandle() { hs_drop_flag(handle); return true; }
    }
    [DllImport(Lib)] internal static extern Flag hs_flag();
    [DllImport(Lib)][return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool hs_slices(PlanarHandle run,[Out] int[] ids,nuint n);
    [DllImport(Lib)][return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool hs_grid(PlanarHandle run, [Out] double[] xy, nuint n, [Out] int[] tri, nuint m);
    [DllImport(Lib)] internal static extern void hs_cancel(Flag flag);
    [DllImport(Lib)] static extern void hs_drop_flag(IntPtr flag);
    [DllImport(Lib)] internal static extern PlanarHandle hs_planar(byte[] input, nuint len, Flag flag, [Out] byte[] error, nuint cap);
    [DllImport(Lib)] internal static extern void hs_planar_stats(PlanarHandle run, [Out] double[] stats);
    [DllImport(Lib)] static extern nuint hs_planar_info(PlanarHandle run, [MarshalAs(UnmanagedType.I1)] bool report, [Out] byte[]? buffer, nuint capacity);
    [DllImport(Lib)][return: MarshalAs(UnmanagedType.I1)] internal static extern bool hs_planar_step(PlanarHandle run, [Out] double[] state);
    [DllImport(Lib)][return: MarshalAs(UnmanagedType.I1)] internal static extern bool hs_planar_field(PlanarHandle run, [Out] double[] field, nuint count);
    [DllImport(Lib)] static extern void hs_planar_free(IntPtr run);
    protected override bool ReleaseHandle() { hs_planar_free(handle); return true; }
    internal T Read<T>(bool report)
    {
        var length = hs_planar_info(this, report, null, 0);
        if (length == 0) throw new InvalidDataException("Empty native result.");
        var data = new byte[length];
        if (hs_planar_info(this, report, data, length) != length) throw new InvalidDataException("Result size mismatch.");
        return JsonSerializer.Deserialize<T>(data, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    }
}

public sealed class PlanarSolver : IThermalSolver
{
    sealed record Metadata(int Vertices, int Elements, Dictionary<int,double> Lengths,
        double Angle, double Min, double Max, int Merged, double Step, double? Limit, bool Unbounded);
    readonly PlanarHandle.Flag cancellation;
    readonly CancellationTokenRegistration registration;
    readonly PlanarHandle handle;
    internal PlanarHandle Handle => handle;
    readonly Plate plate;
    public GridData Grid { get; }
    public double Time { get; private set; }
    public double StepSize { get; private set; }
    public double Rate { get; private set; } = double.PositiveInfinity;
    bool Steady => Rate < plate.Options.SteadyTolerance && plate.Settled(Time);
    bool End => plate.Options.FinalTime > 0 && Time >= plate.Options.FinalTime;
    public bool Finished => Steady || End;
    public void Dispose() { registration.Dispose(); cancellation.Dispose(); handle.Dispose(); }
    public PlanarSolver(Plate p, CancellationToken cancel = default)
    {
        plate = p;
        var opt = p.Options;
        var sizes = p.Effective;
        bool layered = p.Layered;
        var keys = new List<SideKey>();
        double[] XY(Position q) => [q.X / 1000, q.Y / 1000];
        object Condition(Edge e) => new
        {
            @fixed = e.Type == Kind.Temperature ? (double?)e.Value : null,
            h = e.Type == Kind.Convection ? e.H : 0,
            air = e.Value,
            flux = e.Heat
        };
        object Ring(int i)
        {
            var s = p.Region(i);
            var mat = i < 0 ? p.Base : s.Material;
            var sides = p.Boundary(i).Select((side, j) => new
            {
                start = XY(s.Along(j, 0)),
                sweep = side.Sweep * Math.PI / 180,
                size = (side.Spacing ?? s.Spacing ?? (mat == Material.Void ? sizes.Hole : sizes.Edge)) / 1000,
                spans = side.Parts.Select((part, k) => { keys.Add(new(i, j, k)); return new[] { part.Start, keys.Count - 1 }; }).ToArray()
            }).ToArray();
            return new { range = layered && i>=0 ? new[] { (s.FromZ??0)/1000,(s.ToZ??p.Depth)/1000 } : null,
                radius = s.Circle ? s.W / 1000 : (double?)null, material = mat == Material.Void ? null : (int?)mat, sides };
        }
        var rings = Enumerable.Range(-1, p.Shapes.Length + 1).Select(Ring).ToArray();
        var input = JsonSerializer.SerializeToUtf8Bytes(new
        {
            physics=p.Physics==null?null:p.PhysicsWire(keys.Select(p.Get).Concat(new[]{4,5}.Select(i=>p.Edges.ElementAtOrDefault(i)??new())).ToArray()),
            rings,
            disks = p.Shapes.Select((s, i) => (s, i)).Where(x => x.s.FixedTemperature != null).Select(x => new double[] { x.i + 1, x.s.FixedTemperature!.Value }),
            spots = p.Points.Where(pt => p.Solid(pt.Position)).Select(pt => new object[] { XY(pt.Position), p.Slice(pt.Position.Z), pt.Temperature }),
            loads = p.Sources.Select(l => new
            {
                region = l.Region + 1,
                a = l.A is Position a ? XY(a) : null,
                b = l.B is Position b ? XY(b) : null,
                power = l.Power,
                total = l.Total,
                profile = l.Variation?.Wire(l.Power),
                z = new[] { l.From / 1000, (l.To ?? p.ThicknessMm) / 1000 }
            }),
            max = p.Target / 1000,
            growth = sizes.Growth,
            segments = sizes.Segments,
            across = sizes.Across,
            thickness = p.ThicknessMm / 1000,
            layers = p.Nz,
            initial = p.Initial,
            materials = Enumerable.Range(0,5+p.Extra.Length).Select(i=>(Material)i).Select(m => m == Material.Custom && p.Custom == null ? new double[] { 0, 0 } : new[] { p.Conductivity(m), p.Capacity(m) }),
            sides = keys.Select(k => new object[] { Condition(p.Get(k)), p.Get(k).Total }),
            faces = new[] { 4, 5 }.Select(i => Condition(p.Edges.ElementAtOrDefault(i) ?? new Edge())),
            settings = new { order = opt.Scheme==Integrator.SemiImplicit?1:(int)opt.Scheme, dt = opt.Dt, end = opt.FinalTime, method = opt.Method.ToString(), accuracy = opt.Accuracy switch { Accuracy.Low => .5, Accuracy.High => .02, _ => .1 } }
        });
        var flag = PlanarHandle.hs_flag();
        var watch = cancel.Register(() => PlanarHandle.hs_cancel(flag));
        var error = new byte[512];
        handle = PlanarHandle.hs_planar(input, (nuint)input.Length, flag, error, 512);
        if (handle.IsInvalid) { watch.Dispose(); flag.Dispose(); cancel.ThrowIfCancellationRequested(); throw new InvalidDataException(Encoding.UTF8.GetString(error).TrimEnd('\0')); }
        registration = watch;
        cancellation = flag;
        try
        {
            cancel.ThrowIfCancellationRequested();
            var meta = handle.Read<Metadata>(false);
            double[] xy = new double[meta.Vertices * 2];
            int[] tri = new int[meta.Elements * 4];
            if (!PlanarHandle.hs_grid(handle, xy, (nuint)xy.Length, tri, (nuint)tri.Length))
                throw new InvalidDataException("Grid size mismatch.");
            double[][] points = new double[meta.Vertices][];
            int[][] triangles = new int[meta.Elements][];
            for (int i=0; i<points.Length; i++) points[i] = [xy[2*i], xy[2*i+1]];
            for (int i=0; i<triangles.Length; i++) triangles[i] = tri.AsSpan(4*i,4).ToArray();
            Grid = new(points, triangles, meta.Lengths, meta.Angle, meta.Min, meta.Max, meta.Merged, meta.Step, meta.Limit, meta.Unbounded);
            if (layered)
            {
                var ids=new int[checked(meta.Elements*p.Nz)];
                if (!PlanarHandle.hs_slices(handle,ids,(nuint)ids.Length)) throw new InvalidDataException("Layer size mismatch.");
                Grid.SliceMaterials=ids;
                for (int i=0;i<triangles.Length;i++) triangles[i]=[.. triangles[i],i];
            }
            Grid.Index(keys.ToArray(), p, cancel);
            StepSize = Grid.Step;
        }
        catch { Dispose(); throw; }
    }
    public void Step()
    {
        if (End) return;
        var state = new double[2];
        if (!PlanarHandle.hs_planar_step(handle, state)) throw new ArithmeticException("The planar solve failed.");
        StepSize = state[0] - Time; Time = state[0]; Rate = state[1];
    }
    public Frame Snapshot()
    {
        var values = new double[Grid.Points.Length * plate.Nz];
        if (!PlanarHandle.hs_planar_field(handle, values, (nuint)values.Length)) throw new InvalidDataException("Invalid field size.");
        double[] stats = new double[4];
        PlanarHandle.hs_planar_stats(handle, stats);
        var rates = Time == 0 ? new Dictionary<string, double>() : handle.Read<Dictionary<string, double>>(true);
        return new(Time, Rate, values, new double[6], Steady, End, StepSize) { Grid = Grid, Balance = rates, OutsideRange = plate.OutsideRange(stats), Factorizations = (int)stats[2], PeakLocalError = stats[3] };
    }
}
