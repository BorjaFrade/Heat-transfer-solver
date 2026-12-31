namespace HeatEditor.Core;

public enum Material { Steel, Copper, Aluminum, Void, Custom }
public enum Kind { Insulated, Temperature, Convection }
public readonly record struct Position(double X, double Y, double Z = 0);
public record FixedPoint(Position Position, double Temperature);
public partial record Shape(bool Circle, double X, double Y, double W, double H, Material Material)
{
    // W is the radius for circles. Rectangles start at their top-left corner.
    public bool Contains(double x, double y) => Path != null ? InsidePath(x, y) : Circle
        ? (x - X) * (x - X) + (y - Y) * (y - Y) <= W * W
        : x >= X && x <= X + W && y >= Y && y <= Y + H;
}
public record Edge(Kind Type = Kind.Insulated, double Value = 20, double H = 50, double Heat = 0, bool Total = false);
public partial record Plate(double Width, double Height, double Cell, Material Base, double Initial,
    Shape[] Shapes, Edge[] Edges, Position[] Probes)
{
    public double? BarAreaMm2 { get; init; }
    public CustomMaterial? Custom { get; init; }
    public FixedPoint[] Points { get; init; } = [];
    public Settings Options { get; init; } = new();
    public string[] ProbeNames { get; init; } = ["A", "B"];
    public string[] ProbeColors { get; init; } = ["#B02A5F", "#3986AB"];
    public bool OneDimensional => Options.Geometry == GeometryKind.Bar || Radial;
    /// Strip along a radius. Only the solver and older files use it.
    public bool Radial => Options.Geometry is GeometryKind.Cylinder or GeometryKind.Sphere && Outline == null;
    public int SideCount => OneDimensional ? 2 : Options.Geometry == GeometryKind.Block ? 6 : 4;
    public int Nz => Options.Geometry == GeometryKind.Block ? Options.Layers : 1;
    public int Plane => Nx * Ny;
    public int Count => Plane * Nz;
    public double Depth => Options.DepthMm > 0 ? Options.DepthMm : Nz * Cell;
    public double Dx => Width / Nx;
    public double Dy => Height / Ny;
    public double Dz => Depth / Nz;
    public string SpacingText => string.Join(" × ", (OneDimensional ? new[] { Dx } : Options.Geometry == GeometryKind.Block ? new[] { Dx, Dy, Dz } : new[] { Dx, Dy }).Select(d => d.ToString("G6", System.Globalization.CultureInfo.InvariantCulture)).Distinct()) + " mm";
    public string SizeText => (Spherical ? $"Ø {Width:G6}" : Radial ? $"{Options.InnerRadius:G6}–{Options.InnerRadius + Width:G6}" : OneDimensional ? $"{Width:G6}" : $"{Width:G6} × {Height:G6}" + (Options.Geometry == GeometryKind.Block ? $" × {Depth:G6}" : "")) + " mm";
    public int Slice(double z) => Math.Clamp((int)(z / Dz), 0, Nz - 1);
    public Position Center(int index) => new((index % Nx + .5) * Dx, OneDimensional ? Height / 2 : (index / Nx % Ny + .5) * Dy, Nz > 1 ? (index / Plane + .5) * Dz : 0);
    public bool Solid(Position position)
    {
        if(Imported!=null)return Imported.Grid.Cells[Index(position)]>=0;
        var c = OneDimensional ? Center(Index(position)) : position;
        return At(c.X, c.Y, (Slice(c.Z)+.5)*Dz) != Material.Void;
    }
    public int Nx => Math.Max(1, (int)Math.Round(Width / Cell));
    public int Ny => OneDimensional ? 1 : Math.Max(1, (int)Math.Round(Height / Cell));
    public int Index(Position p) => Math.Clamp((int)(p.X / Dx), 0, Nx - 1)
        + Nx * Math.Clamp((int)(p.Y / Dy), 0, Ny - 1) + Plane * Slice(p.Z);
    public int Hit(double x, double y, double z=0) => Array.FindLastIndex(Shapes, s => (Options.Geometry!=GeometryKind.Block || s.Active(z)) && s.Contains(x, y));
    public Material At(double x, double y, double z=0) => Imported!=null ? Imported.At(Index(new(x,y,z))) : Outline != null && !Outline.Contains(x, y) ? Material.Void : Hit(x, y, z) is int i && i >= 0 ? Shapes[i].Material : Base;
}

// Edits use copy-on-write arrays. A complete pointer gesture commits one revision.
public class History(Plate initial)
{
    readonly Stack<Plate> past = new(), future = new();
    public Plate Current { get; private set; } = initial;
    public void UpdateProbes(Position[] probes, string[] names, string[] colors) =>
        Current = Current with { Probes = probes, ProbeNames = names, ProbeColors = colors };
    public bool CanUndo => past.Count > 0;
    public bool CanRedo => future.Count > 0;
    public void Commit(Plate next)
    {
        past.Push(Current);
        future.Clear();
        Current = next.Follow(Current);
    }
    public void Move(bool redo)
    {
        var from = redo ? future : past;
        if (!from.TryPop(out var next)) return;
        (redo ? past : future).Push(Current);
        Current = next;
    }
}
