using System.Text.Json;
using System.Text.Json.Serialization;

namespace HeatEditor.Core;

public enum GeometryKind { Bar, Plate, Block, Cylinder, Sphere }
public enum Integrator { Explicit, Implicit, BDF2, BDF3 }
public enum Accuracy { Normal, Low, High }
public enum LinearMethod { CG, GaussSeidel, LU, QR }

public record Settings
{
    public GeometryKind Geometry { get; init; } = GeometryKind.Plate;
    public Integrator Scheme { get; init; }
    public Accuracy Accuracy { get; init; }
    public LinearMethod Method { get; init; }
    public double Dt { get; init; }
    public double FinalTime { get; init; }
    public double SteadyTolerance { get; init; } = .002;
    public double Tolerance { get; init; } = 1e-9;
    public int Iterations { get; init; } = 1000;
    public int Layers { get; init; } = 5;
    public double InnerRadius { get; init; }
    public bool Grid { get; init; }
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public void Validate(Plate p)
    {
        static void Check(bool ok, string field) { if (!ok) throw new InvalidDataException(field); }
        Check(Dt is >= 0 and <= 1e8, "settings.dt");
        Check(FinalTime is >= 0 and <= 1e10, "settings.final_time");
        Check(SteadyTolerance is >= 0 and <= 100 && (FinalTime > 0 || SteadyTolerance > 0), "settings.steady_tolerance");
        Check(Tolerance is >= 1e-14 and <= .01, "settings.tolerance");
        Check(Iterations is >= 1 and <= 10000, "settings.iterations");
        Check(Layers is >= 1 and <= 1000, "settings.layers");
        Check(InnerRadius is >= 0 and <= 100000, "settings.inner_radius");
        Check(p.Cell >= .01 && p.Cell <= Math.Min(p.Width, p.Height) &&
            Math.Abs(p.Width / p.Cell - p.Nx) < 1e-8 && (p.OneDimensional || Math.Abs(p.Height / p.Cell - p.Ny) < 1e-8), "domain.cell_mm");
        long count = (long)p.Nx * p.Ny * p.Nz;
        Check(count is >= 1 and <= 250000, "domain.size_mm");
        int band = p.Nz > 1 ? p.Nx * p.Ny : p.Ny > 1 ? p.Nx : 1;
        if (Scheme != Integrator.Explicit)
        {
            Check(Method != LinearMethod.QR || count <= 400, "settings.QR");
            Check(Method != LinearMethod.LU || (count * (2L * band + 1) <= 6000000 && count * band * band <= 200000000), "settings.LU");
        }
        Check(p.Points.Select(pt => p.Index(pt.Position)).Distinct().Count() == p.Points.Length, "fixed_points");
    }
}
