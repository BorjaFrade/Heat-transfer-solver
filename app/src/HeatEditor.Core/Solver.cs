using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text.Json;

namespace HeatEditor.Core;

public record Frame(double Time, double Rate, double[] Temperature, double[] Flux,
    bool Steady, bool AtEnd, double Dt, string? Error = null)
{
    public int Iterations {get;init;}
    public bool OutsideRange { get; init; }
    public int Factorizations { get; init; }
    public double PeakLocalError { get; init; }
    public GridData? Grid { get; init; }
    public Dictionary<string, double> Balance { get; init; } = [];
    public bool Finished => Steady || AtEnd || Error != null;
}

public interface IThermalSolver : IDisposable
{
    double Time { get; }
    double StepSize { get; }
    double Rate { get; }
    bool Finished { get; }
    void Step();
    Frame Snapshot();
    /// Triangles that carry the field. Bars have none.
    GridData? Grid => null;
}

internal sealed class NativeSession : SafeHandleZeroOrMinusOneIsInvalid
{
    public NativeSession() : base(true) { }
    [DllImport(Library)] internal static extern void hs_extrema(NativeSession session, [Out] double[] values);
    [DllImport(Library)] internal static extern void hs_zone_flux(NativeSession session,[Out] double[] values,nuint count);
    const string Library = "heat_solver_rs";
    [DllImport(Library)][return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool hs_applied(NativeSession session, [Out] double[] values, nuint count);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern double hs_memory(int nx, int ny, int nz, [MarshalAs(UnmanagedType.I1)] bool qr);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern NativeSession hs_cells(byte[] input, nuint length, out double step,
        nuint n, double[] k, double[] capacity, double[] t, byte[] pinned, int[] regions, PlanarHandle.Flag flag);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool hs_step(NativeSession session, out double time, out double rate, out double actual);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void hs_snapshot(NativeSession session, [Out] double[] temperatures, [Out] double[] flux);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    static extern void hs_free(IntPtr session);
    protected override bool ReleaseHandle() { hs_free(handle); return true; }
}

// The managed layer rasterizes editor geometry and owns the native handle.
// Rust assembles the finite-volume operator and owns both temperature buffers.
public sealed class Solver : IThermalSolver
{
    public static double K(Material m, CustomMaterial? custom = null) => m switch { Material.Steel => 45, Material.Copper => 400, Material.Aluminum => 205, Material.Custom => Require(custom).Conductivity, _ => 0 };
    public static double Capacity(Material m, CustomMaterial? custom = null) => m switch { Material.Steel => 3.75e6, Material.Copper => 3.45e6, Material.Aluminum => 2.42e6, Material.Custom => Require(custom).VolumetricCapacity, _ => 0 };
    static CustomMaterial Require(CustomMaterial? custom) => custom ?? throw new InvalidDataException("custom_material");
    readonly PlanarHandle.Flag flag;
    readonly CancellationTokenRegistration registration;
    readonly NativeSession session;
    internal NativeSession Handle => session;
    readonly Plate plate;
    public double Time { get; private set; }
    public double StepSize { get; private set; }
    public double Rate { get; private set; } = double.PositiveInfinity;
    bool Steady => Rate < plate.Options.SteadyTolerance && plate.Settled(Time);
    bool AtEnd => plate.Options.FinalTime > 0 && Time >= plate.Options.FinalTime;
    public bool Finished => Steady || AtEnd;

    public Solver(Plate plate, double[]? initial = null, CancellationToken cancel = default)
    {
        this.plate = plate;
        var opt = plate.Options;
        opt.Validate(plate);
        int n = plate.Count;
        var values = initial?.ToArray() ?? Enumerable.Repeat(plate.Initial, n).ToArray();
        if (values.Length != n) throw new ArgumentException(nameof(initial));
        var conductivity = new double[n];
        var capacity = new double[n];
        var pinned = new byte[n];
        if(plate.Imported is {} solid)
        {
            for(int i=0;i<n;i++)
            {
                if(i%1024==0) cancel.ThrowIfCancellationRequested();
                var m=solid.At(i);
                conductivity[i]=plate.Conductivity(m);
                capacity[i]=plate.Capacity(m);
            }
        }
        else for (int i = 0; i < plate.Plane; i++)
        {
            var center = plate.Center(i);
            var material = plate.At(center.X, center.Y);
            for (int j = i; j < n; j += plate.Plane)
            {
                conductivity[j] = plate.Conductivity(material);
                capacity[j] = plate.Capacity(material);
            }
        }
        foreach (var point in plate.Points)
        {
            int index = plate.Index(point.Position);
            if (conductivity[index] == 0) continue;
            values[index] = point.Temperature;
            pinned[index] = 1;
        }
        var edges = Enumerable.Range(0, 6).Select(i =>
        {
            var e = i < plate.Edges.Length ? plate.Edges[i] : new Edge();
            return new object[] { (int)e.Type, e.Value, e.H };
        });
        var data = JsonSerializer.SerializeToUtf8Bytes(new
        {
            surface=plate.Imported?.Loads(plate),
            dims = new[] { plate.Nx, plate.Ny, plate.Nz },
            dx = plate.Dx / 1000,
            spacing = opt.Geometry == GeometryKind.Bar && plate.BarAreaMm2 is double area
                ? new[] { plate.Dx/1000, plate.Height/1000, area/plate.Height/1000 }
                : plate.OneDimensional ? null : new[] { plate.Dx / 1000, plate.Dy / 1000, plate.Options.Geometry == GeometryKind.Block ? plate.Dz / 1000 : 1.0 },
            geometry = opt.Geometry.ToString(),
            radius = opt.InnerRadius / 1000,
            edges,
            loads = plate.OneDimensional ? new
            {

                zones = plate.Sources.Where(l => l.Region.HasValue).Select(l => new object?[] { l.Region!.Value + 1, l.Power, l.Total, l.Variation?.Wire(l.Power) }),
                ends = plate.Edges.Take(2).Select(e => new object[] { e.Heat, e.Total })
            } : null,
            dt = opt.Dt,
            end = opt.FinalTime,
            order = (int)opt.Scheme,
            accuracy = opt.Accuracy switch { Accuracy.Low => .5, Accuracy.High => .02, _ => .1 },
            method = opt.Method.ToString()
        });
        int[] regions = plate.OneDimensional
            ? Enumerable.Range(0,n).Select(i => plate.Hit(plate.Center(i).X, plate.Height/2)+1).ToArray() : [];
        flag = PlanarHandle.hs_flag();
        registration = cancel.Register(() => PlanarHandle.hs_cancel(flag));
        session = NativeSession.hs_cells(data, (nuint)data.Length, out double step, (nuint)n, conductivity,
            capacity, values, pinned, regions, flag);
        if (session.IsInvalid) { Dispose(); cancel.ThrowIfCancellationRequested(); throw new InvalidDataException("Invalid solver configuration."); }
        StepSize = step;
    }
    public void Step()
    {
        if (AtEnd) return;
        if (!NativeSession.hs_step(session, out double time, out double rate, out double actual))
            throw new ArithmeticException("The linear solve failed. Try a smaller time step or a coarser mesh.");
        Time = time; Rate = rate; StepSize = actual;
    }
    /// Power that each source applied in the last step.
    internal double[] Powers()
    {
        var powers = plate.Sources.Select(l => l.Power).ToArray();
        var varying = Enumerable.Range(0, powers.Length).Where(i => plate.Sources[i].Variation != null).ToArray();
        var values = new double[varying.Length];
        if (!NativeSession.hs_applied(session, values, (nuint)values.Length)) throw new InvalidDataException("sources");
        for (int i = 0; i < varying.Length; i++) powers[varying[i]] = values[i];
        return powers;
    }
    public Frame Snapshot()
    {
        var values = new double[plate.Count]; var flux = new double[6];
        NativeSession.hs_snapshot(session, values, flux);
        double[] stats = new double[2];
        NativeSession.hs_extrema(session, stats);
        Dictionary<string,double> balance=[];
        if(plate.Imported is {} solid)
        {
            double[] rates=new double[solid.Grid.Zones.Length+3];
            NativeSession.hs_zone_flux(session,rates,(nuint)rates.Length);
            for(int i=0;i<rates.Length-3;i++)balance[$"Zone({i+1})"]=rates[i];
            balance["Stored"]=rates[^3];
            balance["Fixed"]=rates[^2];balance["Generation"]=rates[^1];
        }
        return new(Time, Rate, values, flux, Steady, AtEnd, StepSize) { Balance=balance,OutsideRange = plate.OutsideRange(stats) };
    }
    public void Dispose() { registration.Dispose(); flag.Dispose(); session.Dispose(); }
}

public partial record Plate
{
    internal bool OutsideRange(double[] extrema)
    {
        if (Sources.Length != 0 || Imported?.File.WattsPerM3.Any(q => q != 0) == true) return false;
        IEnumerable<Edge> boundaries = Imported!=null?Imported.File.Boundaries:OneDimensional ? Edges.Take(2).Skip(Radial && Options.InnerRadius == 0 ? 1 : 0)
            : Enumerable.Range(-1, Shapes.Length+1).SelectMany(Keys).Select(Get).Concat(Edges.Skip(4));
        double lo = Initial, hi = Initial;
        void Include(double t) { lo = Math.Min(lo,t); hi = Math.Max(hi,t); }
        foreach (var edge in boundaries)
        {
            if (edge.Heat != 0) return false;
            if (edge.Type != Kind.Insulated) Include(edge.Value);
        }
        foreach (var point in Points) Include(point.Temperature);
        foreach (var shape in Shapes) if (shape.FixedTemperature is double t) Include(t);
        double margin = .001 * (hi-lo);
        return extrema[0] < lo-margin || extrema[1] > hi+margin;
    }
}
