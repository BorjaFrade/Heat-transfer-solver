using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace HeatEditor.Core;

public record ThermalProperty(double[][]? K = null, double[][]? C = null);
public record Contact(int A, int B, double Resistance);
public record BoundaryLaw(int Index, Variation? Temperature = null, Variation? Film = null, Variation? Flux = null, double Emissivity = 0, double Environment = 20, Variation? Surroundings = null);
public record ThermalPhysics(BoundaryLaw[] Boundaries, double? Instant = null,
    Dictionary<int, Variation>? Generation = null, Dictionary<int, Variation>? Fixed = null, Contact[]? Contacts = null, Dictionary<int, double[]>? Axes = null,
    Dictionary<int, ThermalProperty>? Properties = null, double Tolerance = 1e-9, int IterationLimit = 80)
{
    [System.Text.Json.Serialization.JsonIgnore] public bool Nonlinear => Properties?.Count > 0 || Boundaries.Any(b => b.Emissivity > 0);
    public IEnumerable<Variation> Tables() => Boundaries.SelectMany(b => new[] { b.Temperature, b.Film, b.Flux, b.Surroundings })
        .OfType<Variation>().Concat(Generation?.Values.AsEnumerable() ?? []).Concat(Fixed?.Values.AsEnumerable() ?? []);

    public void Validate(Plate p)
    {
        var edges = p.PhysicsEdges();
        if (p.Initial < -273.15 || p.Points.Any(x => x.Temperature < -273.15) || edges.Any(e => e.Type != Kind.Insulated && e.Value < -273.15))
            throw new InvalidDataException("Temperature below absolute zero.");
        static bool Invalid(double[][]? rows) => rows != null && (rows.Length is 0 or > 10000 ||
            rows.Any(r => r is not { Length: 2 } || !(r[0] >= -273.15 && double.IsFinite(r[0]) && r[1] > 0 && double.IsFinite(r[1]))) ||
            rows.Zip(rows.Skip(1)).Any(pair => pair.First[0] >= pair.Second[0]));
        if (!(Tolerance > 0 && Tolerance <= 1) || IterationLimit is < 1 or > 1000 ||
            Properties?.Any(k => k.Value == null || k.Value.K == null && k.Value.C == null || Invalid(k.Value.K) || Invalid(k.Value.C)) == true)
            throw new InvalidDataException("Invalid material table or iteration controls.");
        foreach (var m in Properties?.Keys.AsEnumerable() ?? []) _ = p.Spec((Material)m);
        int max = p.Imported?.File.Bodies.Length ?? (5 + p.Extra.Length);
        if (Axes is { Count: > 0 } && (p.Options.Geometry is GeometryKind.Cylinder or GeometryKind.Sphere ||
            Axes.Any(a => a.Key < 0 || a.Key == 3 || a.Key >= 5 + p.Extra.Length || a.Value is not { Length: 3 } || a.Value.Any(k => !(k > 0 && double.IsFinite(k))))))
            throw new InvalidDataException("Use positive domain-axis conductivities on Cartesian geometry only.");
        if (Contacts?.Any(c => c == null || c.A == c.B || Math.Min(c.A, c.B) < 0 || Math.Max(c.A, c.B) >= max || !(c.Resistance >= 0 && double.IsFinite(c.Resistance))) == true ||
            Contacts?.DistinctBy(c => (Math.Min(c.A, c.B), Math.Max(c.A, c.B))).Count() != Contacts?.Length ||
            Boundaries == null || Boundaries.Any(b => b == null || b.Index < 0 || b.Index >= edges.Length)
            || Boundaries.Select(b => b.Index).Distinct().Count() != Boundaries.Length || Instant is double t && (!double.IsFinite(t) || t < 0)
            || Tables().Any(v => v == null || v.Type != VariationKind.Table || !v.Valid || v.Points!.GroupBy(r => r[0]).Any(g => g.Count() > 2))
            || Boundaries.Any(b => !(b.Emissivity >= 0 && b.Emissivity <= 1 && b.Environment >= -273.15) ||
                b.Emissivity > 0 && edges[b.Index].Type == Kind.Temperature || b.Surroundings?.Points!.Any(r => r[1] < -273.15) == true ||
                b.Temperature?.Points!.Any(r => r[1] < -273.15) == true ||
                b.Film?.Points!.Any(r => r[1] < 0) == true)
            || Fixed?.Any(k => k.Key < 0 || k.Key >= p.Points.Length || k.Value.Points!.Any(r => r[1] < -273.15)) == true
            || Generation?.Keys.Any(i => i < 0 || i >= (p.Imported?.File.Bodies.Length ?? 0)) == true)
            throw new InvalidDataException("Invalid boundary or time table.");
    }
}
public partial record Plate
{
    public ThermalPhysics? Physics { get; init; }
    public Edge[] PhysicsEdges() => Imported?.File.Boundaries ?? (OneDimensional ? Edges.Take(2).ToArray() :
        Enumerable.Range(-1, Shapes.Length + 1).SelectMany(Keys).Select(Get)
        .Concat(new[] { 4, 5 }.Select(i => Edges.ElementAtOrDefault(i) ?? new())).ToArray());

    internal object PhysicsWire(Edge[] edges)
    {
        var o = Options;
        return new
        {
            properties = (Physics!.Properties ?? []).ToDictionary(x => x.Key, x =>
            {
                var m = (Material)x.Key;
                return new { k = x.Value.K, c = x.Value.C, rho = Spec(m).Density, capacity = Capacity(m), @base = Conductivity(m) };
            }),
            tol = Physics.Tolerance,
            limit = Physics.IterationLimit,
            initial = Initial,
            axes = Physics!.Axes ?? [],
            contacts = (Physics!.Contacts ?? []).Where(c => c.Resistance > 0).Select(c => new object[] { c.A, c.B, c.Resistance }),
            settings = new { order = (int)o.Scheme, dt = o.Dt, end = o.FinalTime, method = o.Method.ToString(), accuracy = o.Accuracy switch { Accuracy.Low => .5, Accuracy.High => .02, _ => .1 } },
            points = Points.Select((pt, i) => new object?[] { Index(pt.Position), pt.Temperature, Physics!.Fixed?.GetValueOrDefault(i)?.Wire(0) }),
            laws = edges.Select((e, i) =>
            {
                var b = Physics!.Boundaries.FirstOrDefault(b => b.Index == i);
                string name = Imported != null ? $"Zone({i + 1})" : OneDimensional ? $"End({i})" : i < edges.Length - 2 ? $"Side({i})" : $"Face({i - edges.Length + 2})";
                return new
                {
                    name,
                    epsilon = b?.Emissivity ?? 0,
                    env = b?.Environment ?? 20,
                    surroundings = b?.Surroundings?.Wire(0),
                    kind = (int)e.Type,
                    value = e.Value,
                    h = e.H,
                    q = e.Heat,
                    total = e.Total,
                    temperature = b?.Temperature?.Wire(0),
                    film = b?.Film?.Wire(0),
                    flux = b?.Flux?.Wire(0)
                };
            })
        };
    }
}

internal sealed class PhysicsHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public PhysicsHandle() : base(true) { }
    const string Lib = "heat_solver_rs";
    [DllImport(Lib)] internal static extern PhysicsHandle hs_take_system(PlanarHandle mesh);
    [DllImport(Lib)] internal static extern PhysicsHandle hs_system(byte[] input, nuint length, PlanarHandle.Flag flag);
    [DllImport(Lib)] internal static extern double hs_proposed(PhysicsHandle h);
    [DllImport(Lib)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool hs_advance(PhysicsHandle h, PlanarHandle.Flag flag, double instant, [Out] double[] state);
    [DllImport(Lib)] internal static extern nuint hs_result(PhysicsHandle h, [Out] double[] field, nuint count, [Out] byte[]? data, nuint size);
    [DllImport(Lib)] static extern void hs_drop_system(IntPtr h);
    protected override bool ReleaseHandle() { hs_drop_system(handle); return true; }
}

internal sealed class PhysicsSolver : IThermalSolver
{
    readonly Plate p;
    readonly PhysicsHandle handle;
    readonly PlanarHandle.Flag flag;
    readonly CancellationTokenRegistration watch;
    readonly CancellationToken token;
    public GridData? Grid { get; }
    public double Time { get; private set; }
    public double Rate { get; private set; } = double.PositiveInfinity;
    public double StepSize { get; private set; }
    bool Steady => Rate < p.Options.SteadyTolerance && p.Settled(Time);
    bool End => p.Options.FinalTime > 0 && Time >= p.Options.FinalTime;
    public bool Finished => Steady || End;
    public PhysicsSolver(Plate plate, CancellationToken cancel)
    {
        p = plate; token = cancel;
        p.Physics!.Validate(p);
        p.Options.Validate(p);
        if (!p.UsesCells)
        {
            using var mesh = new PlanarSolver(p, cancel);
            Grid = mesh.Grid;
            handle = PhysicsHandle.hs_take_system(mesh.Handle);
        }
        else
        {
            var o = p.Options;
            var ids = new int[p.Count]; var regions = new int[p.Count];
            for (int i = 0; i < ids.Length; i++)
            {
                if (i % 1024 == 0) token.ThrowIfCancellationRequested();
                var q = p.Center(i);
                ids[i] = (int)(p.Imported?.At(i) ?? p.At(q.X, q.Y));
                regions[i] = p.Imported?.Grid.Cells[i] ?? (p.Hit(q.X, q.Y) + 1);
            }
            var data = JsonSerializer.SerializeToUtf8Bytes(new
            {
                point_profiles = p.Imported == null ? [] : p.Sources.Select(l => l.Variation?.Wire(l.Power)).ToArray(),
                projection = p.Imported?.Grid.Contacts,
                spec = p.PhysicsWire(p.PhysicsEdges()),
                ids,
                regions,
                materials = Enumerable.Range(0, 5 + p.Extra.Length).Select(i => (Material)i)
                    .Select(m => m == Material.Custom && p.Custom == null ? new double[] { 0, 0 } : new[] { p.Conductivity(m), p.Capacity(m) }),
                sources = p.Imported is { } solid ? solid.File.WattsPerM3.Select((w, i) => new object?[] { i, w, false, p.Physics.Generation?.GetValueOrDefault(i)?.Wire(w) })
                    : p.Sources.Select(l => new object?[] { l.Region == -1 ? -1 : l.Region + 1, l.Power, l.Total, l.Variation?.Wire(l.Power) }),
                input = new
                {
                    surface = p.Imported?.Loads(p),
                    dims = new[] { p.Nx, p.Ny, p.Nz },
                    dx = p.Dx / 1000,
                    spacing = p.BarAreaMm2 is double area ? new[] { p.Dx / 1000, p.Height / 1000, area / p.Height / 1000 } :
                        p.Imported != null ? new[] { p.Dx / 1000, p.Dy / 1000, p.Dz / 1000 } : null,
                    geometry = o.Geometry.ToString(),
                    radius = o.InnerRadius / 1000,
                    edges = Array.Empty<int>(),
                    dt = o.Dt,
                    end = o.FinalTime,
                    order = (int)o.Scheme,
                    accuracy = .1,
                    method = o.Method.ToString()
                }
            });
            using var buildFlag = PlanarHandle.hs_flag();
            using var stop = cancel.Register(() => PlanarHandle.hs_cancel(buildFlag));
            handle = PhysicsHandle.hs_system(data, (nuint)data.Length, buildFlag);
        }
        if (cancel.IsCancellationRequested) { handle.Dispose(); cancel.ThrowIfCancellationRequested(); }
        if (handle.IsInvalid) throw new InvalidDataException("Cannot assemble thermal model.");
        flag = PlanarHandle.hs_flag(); watch = token.Register(() => PlanarHandle.hs_cancel(flag));
        StepSize = PhysicsHandle.hs_proposed(handle);
    }
    readonly double[] state = new double[6];
    public void Step() => Advance(-1);
    internal void Advance(double instant)
    {
        token.ThrowIfCancellationRequested();

        if (!PhysicsHandle.hs_advance(handle, flag, instant, state))
        {
            token.ThrowIfCancellationRequested();
            throw new ArithmeticException("Thermal solve did not converge. Check the boundary conditions, reduce the time step or increase the iteration limit.");
        }
        StepSize = state[0] - Time; Time = state[0]; Rate = state[1];
    }
    public Frame Snapshot()
    {
        var field = new double[Grid == null ? p.Count : Grid.Points.Length * p.Nz];
        var n = (nuint)field.Length;
        var size = PhysicsHandle.hs_result(handle, field, n, null, 0);
        var bytes = new byte[size];
        if (size == 0 || PhysicsHandle.hs_result(handle, field, n, bytes, size) != size) throw new InvalidDataException("Invalid field.");
        var balance = JsonSerializer.Deserialize<Dictionary<string, double>>(bytes)!;
        return new(Time, Rate, field, Enumerable.Range(0, 6).Select(i => balance.Where(x => x.Key.EndsWith($"End({i})")).Sum(x => x.Value)).ToArray(), Steady, End, StepSize) { Grid = Grid, Balance = balance, Factorizations = (int)state[5], Iterations = (int)state[3], OutsideRange = state[4] > 0 };
    }
    public void Dispose() { watch.Dispose(); flag.Dispose(); handle.Dispose(); }
}
