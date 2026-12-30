namespace HeatEditor.Core;

// IDs are local to the contour. Coordinates are relative to its origin.
// Splitting a boundary does not change the underlying arc or its ID.
public record Portion(double Start, Edge Condition);
public record Side(int Id, Position Start, double Sweep, Portion[] Parts, double? Spacing = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? Group { get; init; }
}
public readonly record struct SideKey(int Shape, int Index, int Part);
public partial record Shape
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? FromZ { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? ToZ { get; init; }
    public bool Active(double z) => z >= (FromZ ?? 0) && z < (ToZ ?? double.PositiveInfinity);
    public double? FixedTemperature { get; init; }
    public Side[]? Path { get; init; }
    public double? Spacing { get; init; }
    public Side[] Sides(Edge[]? defaults = null)
    {
        if (Path != null) return Path;
        Position[] starts = Circle ? [new(W, 0)] : [new(0, 0), new(W, 0), new(W, H), new(0, H)];
        int[] order = [2, 1, 3, 0];
        return starts.Select((q, i) => new Side(i, q, Circle ? 360 : 0,
            [new(0, defaults?.ElementAtOrDefault(order[i]) ?? new Edge())])).ToArray();
    }
    public static Shape Polygon(Position[] points, Material material)
    {
        if (points.Length < 3) throw new InvalidDataException("A contour needs three vertices.");
        double x = points.Min(p => p.X), y = points.Min(p => p.Y);
        return new(false, x, y, points.Max(p => p.X) - x, points.Max(p => p.Y) - y, material)
        {
            Path = points.Select((p, i) => new Side(i, new(p.X - x, p.Y - y), 0, [new(0, new())])).ToArray()
        };
    }
    public Position Along(int index, double fraction)
    {
        var path = Sides();
        var a = path[index].Start;
        var b = path[(index + 1) % path.Length].Start;
        double angle = path[index].Sweep * Math.PI / 180;
        if (Circle) return new(X + W * Math.Cos(Math.Tau * fraction), Y + W * Math.Sin(Math.Tau * fraction));
        if (Math.Abs(angle) < 1e-10) return new(X + a.X + fraction * (b.X - a.X), Y + a.Y + fraction * (b.Y - a.Y));
        double k = .5 / Math.Tan(angle / 2);
        double cx = (a.X + b.X) / 2 - k * (b.Y - a.Y), cy = (a.Y + b.Y) / 2 + k * (b.X - a.X);
        var (s, c) = Math.SinCos(angle * fraction);
        return new(X + cx + c * (a.X - cx) - s * (a.Y - cy), Y + cy + s * (a.X - cx) + c * (a.Y - cy));
    }
    public IEnumerable<Position> Curve(int index, double from = 0, double to = 1)
    {
        int n = Math.Max(1, (int)Math.Ceiling(Math.Abs(Sides()[index].Sweep) * (to - from) / 3));
        for (int j = 0; j <= n; j++) yield return Along(index, from + (to - from) * j / n);
    }
    bool InsidePath(double x, double y)
    {
        if (Circle) return Math.Pow(x - X, 2) + Math.Pow(y - Y, 2) <= W * W;
        bool inside = false;
        for (int i = 0; i < Path!.Length; i++)
        {
            var a = Along(i, 0);
            foreach (var b in Curve(i))
            {
                if ((a.Y > y) != (b.Y > y) && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
                a = b;
            }
        }
        return inside;
    }
}

public partial record Plate
{
    public bool Layered => Options.Geometry == GeometryKind.Block && Shapes.Any(s=>s.FromZ!=null || s.ToZ!=null);
    public Shape? Outline { get; init; }
    public double Thickness { get; init; } = 1000;
    public double ThicknessMm => Options.Geometry == GeometryKind.Block ? Depth : Spherical ? 1000 : Thickness;
    public Shape Region(int index) => index >= 0 ? Shapes[index] : Outline ?? new Shape(false, 0, 0, Width, Height, Base);
    public Side[] Boundary(int shape)
    {
        var s = Region(shape);
        if (shape < 0) return s.Sides(Edges);
        if (s.Path != null || s.Circle || s.Material == Material.Void || Outline != null) return s.Sides();
        // Legacy solid patches touching the exterior inherit its boundary law.
        return s.Sides([s.X==0?Edges[0]:new(),Math.Abs(s.X+s.W-Width)<1e-8?Edges[1]:new(),
            s.Y==0?Edges[2]:new(),Math.Abs(s.Y+s.H-Height)<1e-8?Edges[3]:new()]);
    }
    public IEnumerable<SideKey> Keys(int shape)
    {
        var path = Boundary(shape);
        for (int i = 0; i < path.Length; i++)
            for (int j = 0; j < path[i].Parts.Length; j++) yield return new(shape, i, j);
    }
    public Edge Get(SideKey key) => Boundary(key.Shape)[key.Index].Parts[key.Part].Condition;
    public Plate ChangeRegion(int i, Shape s) => i < 0 ? this with { Outline = s }
        : this with { Shapes = Shapes.Select((old, j) => i == j ? s : old).ToArray() };
    public Plate ChangeSides(IEnumerable<SideKey> selection, Func<SideKey, Edge, Edge> change)
    {
        var result = this;
        foreach (var group in selection.Distinct().GroupBy(k => k.Shape))
        {
            int i = group.Key;
            var path = result.Boundary(i).ToArray();
            foreach (var key in group)
            {
                var side = path[key.Index];
                var parts = side.Parts.ToArray();
                var bc = change(key, parts[key.Part].Condition);
                if (bc.Type == Kind.Temperature) bc = bc with { Heat = 0, Total = false };
                parts[key.Part] = parts[key.Part] with { Condition = bc };
                path[key.Index] = side with { Parts = parts };
            }
            result = result.ChangeRegion(i, result.Region(i) with { Path = path });
        }
        return result;
    }
    public Plate Split(SideKey key)
    {
        var path = Boundary(key.Shape).ToArray();
        var side = path[key.Index];
        var parts = side.Parts.ToList();
        var current = parts[key.Part];
        double end = parts.ElementAtOrDefault(key.Part + 1)?.Start ?? 1;
        if (current.Condition.Total) current = current with { Condition = current.Condition with { Heat = current.Condition.Heat / 2 } };
        parts[key.Part] = current;
        parts.Insert(key.Part + 1, current with { Start = (current.Start + end) / 2 });
        path[key.Index] = side with { Parts = parts.ToArray() };
        return ChangeRegion(key.Shape, Region(key.Shape) with { Path = path });
    }
}
