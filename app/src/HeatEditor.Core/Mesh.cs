namespace HeatEditor.Core;

// Keep the requested dimensions. Round interval counts independently so
// boundary faces stay on the drawing even for incommensurate lengths.
public static class Mesh
{
    public static double Target(GeometryKind kind, double width, double height, double depth, MeshLevel level, double custom)
    {
        if (level == MeshLevel.Custom) return custom;
        double shortest = kind switch { GeometryKind.Plate => Math.Min(width, height), GeometryKind.Block => Math.Min(width, Math.Min(height, depth)), _ => width };
        return Math.Max(.01, shortest / (level switch { MeshLevel.Coarse => 12, MeshLevel.Fine => 50, _ => 25 }));
    }

    public static bool Intersects(Shape s, double width, double height)
    {
        if (!s.Circle) return s.X < width && s.Y < height && s.X + s.W > 0 && s.Y + s.H > 0;
        double dx = s.X - Math.Clamp(s.X, 0, width), dy = s.Y - Math.Clamp(s.Y, 0, height);
        return dx * dx + dy * dy < s.W * s.W;
    }

    public static Plate Resize(Plate source, Settings options, double width, double height, double depth, double spacing, double initial)
    {
        bool block = options.Geometry == GeometryKind.Block;
        options = options with { Layers = block ? Math.Max(1, (int)Math.Round(depth / spacing)) : 1, DepthMm = block ? depth : 0 };
        var keepShapes = Enumerable.Range(0, source.Shapes.Length).Where(i => Intersects(source.Shapes[i], width, height)).ToArray();
        var outline = source.Outline;
        if (outline != null && (width != source.Width || height != source.Height))
        {
            double sx = width / source.Width, sy = height / source.Height;
            outline = outline with
            {
                X = outline.X * sx,
                Y = outline.Y * sy,
                W = outline.W * (outline.Circle ? Math.Min(sx, sy) : sx),
                H = outline.H * sy,
                Path = outline.Path?.Select(s => s with { Start = new(s.Start.X * sx, s.Start.Y * sy) }).ToArray()
            };
        }
        var p = source with
        {
            Options = options,
            Width = width,
            Height = height,
            Cell = spacing,
            Initial = initial,
            Shapes = keepShapes.Select(i => source.Shapes[i]).ToArray(),
            Outline = outline,
            Sources = source.Sources.Where(l => l.Region == null || l.Region == -1 || keepShapes.Contains(l.Region.Value))
                .Select(l => l.Region is int i && i >= 0 ? l with { Region = Array.IndexOf(keepShapes, i) } : l).ToArray(),
            Points = []
        };
        options.Validate(p);
        bool Inside(Position q) => q.X <= width && (p.OneDimensional || q.Y <= height) && (!block || source.Options.Geometry != GeometryKind.Block || q.Z <= depth);
        Position Map(Position q) => new(q.X, p.OneDimensional ? height / 2 : q.Y,
            !block ? 0 : source.Options.Geometry == GeometryKind.Block ? q.Z : (p.Nz / 2 + .5) * p.Dz);
        var keep = Enumerable.Range(0, source.Probes.Length).Where(i => Inside(source.Probes[i])).ToArray();
        p = p with
        {
            Points = source.Points.Where(f => Inside(f.Position)).Select(f => f with { Position = p.OneDimensional ? p.Center(p.Index(Map(f.Position))) : Map(f.Position) }).ToArray(),
            Probes = keep.Select(i => Map(source.Probes[i])).ToArray(),
            ProbeNames = keep.Select(i => source.ProbeNames[i]).ToArray(),
            ProbeColors = keep.Select(i => source.ProbeColors[i]).ToArray()
        };
        options.Validate(p);
        return p;
    }

    // Report feature widths as well as solid ligaments between voids and
    // adjacent edges. Shape numbers follow the drawing's layer order.
    public static IEnumerable<(int Index, bool Wall)> Thin(Plate p)
    {
        for (int i = 0; i < p.Shapes.Length; i++)
        {
            var s = p.Shapes[i];
            double x = s.Circle ? s.X - s.W : s.X, y = s.Circle ? s.Y - s.W : s.Y;
            double right = Math.Min(p.Width, s.X + s.W), bottom = Math.Min(p.Height, s.Y + (s.Circle ? s.W : s.H));
            if ((right - Math.Max(0, x)) / p.Dx < 3 || (!p.OneDimensional && (bottom - Math.Max(0, y)) / p.Dy < 3))
                yield return (i, false);
            if (s.Material != Material.Void) continue;
            bool narrow(double a, double d) => a > 0 && a < 3 * d;
            bool wall = narrow(x, p.Dx) || narrow(p.Width - right, p.Dx) || (!p.OneDimensional && (narrow(y, p.Dy) || narrow(p.Height - bottom, p.Dy)));
            foreach (var other in p.Shapes.Take(i).Where(o => o.Material == Material.Void))
            {
                if (other.Circle && s.Circle)
                {
                    double gap = Math.Sqrt(Math.Pow(s.X - other.X, 2) + Math.Pow(s.Y - other.Y, 2)) - s.W - other.W;
                    wall |= narrow(gap, Math.Max(p.Dx, p.Dy));
                }
                else
                {
                    double l = other.X - (other.Circle ? other.W : 0), t = other.Y - (other.Circle ? other.W : 0);
                    double r = other.X + other.W, b = other.Y + (other.Circle ? other.W : other.H);
                    if (t < bottom && b > y) wall |= narrow(Math.Max(x - r, l - right), p.Dx);
                    if (l < right && r > x) wall |= narrow(Math.Max(y - b, t - bottom), p.Dy);
                }
            }
            if (wall) yield return (i, true);
        }
    }
}
