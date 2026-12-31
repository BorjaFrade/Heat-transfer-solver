using System.Text.Json;
using System.Text.Json.Serialization;

namespace HeatEditor.Core;

public enum GeometryKind { Bar, Plate, Block, Cylinder, Sphere }
public enum Integrator { Explicit, Implicit, BDF2, BDF3, SemiImplicit }
public enum MeshLevel { Coarse, Normal, Fine, Custom }
public enum Accuracy { Normal, Low, High }
public enum LinearMethod { Automatic, Cholesky, CG, LU, QR }

public record Settings
{
    public GeometryKind Geometry { get; init; } = GeometryKind.Plate;
    public Integrator Scheme { get; init; } = Integrator.BDF2;
    public MeshLevel Level { get; init; } = MeshLevel.Custom;
    public double DepthMm { get; init; }
    public Accuracy Accuracy { get; init; }
    public LinearMethod Method { get; init; }
    public double Dt { get; init; }
    public double FinalTime { get; init; }
    public double SteadyTolerance { get; init; } = .002;
    public int Layers { get; init; } = 5;
    public double InnerRadius { get; init; }
    public bool Grid { get; init; }
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new MaterialKey(), new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public void Validate(Plate p)
    {
        if(Scheme==Integrator.SemiImplicit&&p.Physics?.Nonlinear!=true) throw new InvalidDataException("Semi-implicit Euler needs nonlinear properties or radiation.");
        static void Check(bool ok, string field) { if (!ok) throw new InvalidDataException(field); }
        Check(Dt is >= 0 and <= 1e8, "settings.dt");
        Check(FinalTime is >= 0 and <= 1e10, "settings.final_time");
        Check(SteadyTolerance is >= 0 and <= 100 && (FinalTime > 0 || SteadyTolerance > 0), "settings.steady_tolerance");
        Check(Layers is >= 1 and <= 1000, "settings.layers");
        Check(InnerRadius is >= 0 and <= 100000, "settings.inner_radius");
        Check(p.Cell is >= .01 and <= 10000, "settings.mesh.spacing_mm");
        Check(DepthMm is >= 0 and <= 10000, "settings.depth");
        if (Geometry == GeometryKind.Block)
            foreach (var shape in p.Shapes)
                Check((shape.FromZ??0)>=0 && (shape.ToZ??p.Depth)<=p.Depth && (shape.FromZ??0)<(shape.ToZ??p.Depth), "shape.depth");
        long count = (long)p.Nx * p.Ny * p.Nz;
        Check(count is >= 1 and <= 1000000, "domain.size_mm");
        if (Scheme != Integrator.Explicit && Method is LinearMethod.LU or LinearMethod.QR)
            Check(NativeSession.hs_memory(p.Nx, p.Ny, p.Nz, Method == LinearMethod.QR) <= 1073741824, "settings.memory");
        Check(p.Points.Select(pt => p.Index(pt.Position)).Distinct().Count() == p.Points.Length, "fixed_points");
    }
}
