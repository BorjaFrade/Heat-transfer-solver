namespace HeatEditor.Core;

// Thermal conditions name their surface, fixed point or material by position.
// Edits of the drawing move those positions, so the conditions move with them.
public partial record Plate
{
    /// Keeps each condition on its own surface or fixed point after an edit of `old`.
    public Plate Follow(Plate old)
    {
        if (Physics is not { } physics || Imported != null || old.Imported != null) return this;
        var edges = PhysicsEdges();
        if (ReferenceEquals(physics, old.Physics) && (physics.Boundaries.Length > 0 || physics.Fixed?.Count > 0))
        {
            var laws = physics.Boundaries.ToDictionary(b => b.Index);
            var from = Surfaces(old);
            var boundaries = Surfaces(this).Select((_, i) => (i, source: laws.Count == 0 ? -1 : Origin(old, from, i)))
                .Where(x => laws.ContainsKey(x.source)).Select(x => laws[x.source] with { Index = x.i }).ToArray();
            var points = physics.Fixed?.Count > 0 ? new Dictionary<int, Variation>() : physics.Fixed;
            if (points is { } && physics.Fixed!.Count > 0)
                for (int i = 0; i < Points.Length; i++)
                {
                    int j = Array.FindIndex(old.Points, q => ReferenceEquals(q, Points[i]));
                    if (j < 0 && Points.Length == old.Points.Length) j = i;
                    if (physics.Fixed.TryGetValue(j, out var table)) points[i] = table;
                }
            physics = physics with { Boundaries = boundaries, Fixed = points };
        }
        // A prescribed temperature leaves nothing for radiation to change.
        if (physics.Boundaries.Any(b => b.Emissivity > 0 && b.Index < edges.Length && edges[b.Index].Type == Kind.Temperature))
            physics = physics with { Boundaries = physics.Boundaries.Select(b => edges[b.Index].Type == Kind.Temperature ? b with { Emissivity = 0, Surroundings = null } : b).ToArray() };
        return SameLaws(physics, Physics) ? this : this with { Physics = physics };
    }
    static bool SameLaws(ThermalPhysics a, ThermalPhysics b) => a.Boundaries.SequenceEqual(b.Boundaries) &&
        (ReferenceEquals(a.Fixed, b.Fixed) || a.Fixed?.Count == b.Fixed?.Count && a.Fixed!.All(k => b.Fixed!.TryGetValue(k.Key, out var v) && ReferenceEquals(v, k.Value)));

    // One entry per boundary, in the order of PhysicsEdges. Ends of a bar use
    // part -1, and the faces of a block or plate use shape -2.
    static SideKey[] Surfaces(Plate p) => p.OneDimensional ? [new(-1, 0, -1), new(-1, 1, -1)] :
        [.. Enumerable.Range(-1, p.Shapes.Length + 1).SelectMany(p.Keys), new(-2, 0, 0), new(-2, 1, 0)];

    // Index in `old` of the surface that became number `index`, or -1.
    int Origin(Plate old, SideKey[] from, int index)
    {
        var key = Surfaces(this)[index];
        if (OneDimensional || old.OneDimensional)
        {
            if (OneDimensional && old.OneDimensional) return Radial == old.Radial ? index : -1;
            if (Radial || old.Radial || Outline != null || old.Outline != null) return -1;
            // The ends of a bar are the left and right sides of a rectangle.
            if (OneDimensional) return Array.IndexOf(from, new SideKey(-1, index == 0 ? 3 : 1, 0));
            return key.Shape != -1 ? -1 : key.Index == 3 ? 0 : key.Index == 1 ? 1 : -1;
        }
        if (key.Shape == -2) return Array.IndexOf(from, key);
        int shape = -1;
        if (key.Shape >= 0)
        {
            shape = Array.FindIndex(old.Shapes, s => ReferenceEquals(s, Shapes[key.Shape]));
            if (shape < 0)
            {
                // An edited shape keeps its place.
                if (Shapes.Length != old.Shapes.Length || Shapes.Any(s => ReferenceEquals(s, old.Shapes[key.Shape]))) return -1;
                shape = key.Shape;
            }
        }
        var before = old.Boundary(shape); var after = Boundary(key.Shape);
        if (before.Length == after.Length && before.Zip(after).All(x => x.First.Parts.Length == x.Second.Parts.Length))
            return Array.IndexOf(from, key with { Shape = shape });
        // A side was split or joined. Look for the old one at the same place.
        var parts = after[key.Index].Parts;
        double middle = (parts[key.Part].Start + (key.Part + 1 < parts.Length ? parts[key.Part + 1].Start : 1)) / 2;
        var place = Region(key.Shape).Along(key.Index, middle);
        double best = 1e-3 * Math.Max(Width, Height); int found = -1;
        for (int i = 0; i < before.Length; i++)
            for (int j = 0; j < before[i].Parts.Length; j++)
            {
                double start = before[i].Parts[j].Start, end = j + 1 < before[i].Parts.Length ? before[i].Parts[j + 1].Start : 1;
                var curve = old.Region(shape).Curve(i, start, end).ToArray();
                for (int k = 1; k < curve.Length; k++)
                {
                    double x = curve[k].X - curve[k - 1].X, y = curve[k].Y - curve[k - 1].Y;
                    double t = Math.Clamp(((place.X - curve[k - 1].X) * x + (place.Y - curve[k - 1].Y) * y) / Math.Max(1e-30, x * x + y * y), 0, 1);
                    double distance = double.Hypot(place.X - curve[k - 1].X - t * x, place.Y - curve[k - 1].Y - t * y);
                    if (distance < best) { best = distance; found = Array.IndexOf(from, new SideKey(shape, i, j)); }
                }
            }
        return found;
    }

    ThermalPhysics? WithoutMaterial(int id)
    {
        if (Physics is not { } p) return null;
        int Slot(int m) => m > id ? m - 1 : m;
        Dictionary<int, T>? Shift<T>(Dictionary<int, T>? map) => map?.Where(k => k.Key != id).ToDictionary(k => Slot(k.Key), k => k.Value);
        return p with
        {
            Properties = Shift(p.Properties), Axes = Shift(p.Axes),
            Contacts = Imported != null ? p.Contacts : p.Contacts?.Where(c => c.A != id && c.B != id).Select(c => c with { A = Slot(c.A), B = Slot(c.B) }).ToArray()
        };
    }

    /// Conductivity along a domain axis at a temperature in °C.
    public double Conductivity(Material m, int axis, double temperature)
    {
        double k = Conductivity(m);
        if (Physics?.Axes?.GetValueOrDefault((int)m) is { } axes) k = axes[axis];
        if (Physics?.Properties?.GetValueOrDefault((int)m)?.K is not { } rows) return k;
        int i = Array.FindIndex(rows, r => r[0] >= temperature);
        double now = i < 0 ? rows[^1][1] : i == 0 ? rows[0][1] :
            rows[i - 1][1] + (rows[i][1] - rows[i - 1][1]) * (temperature - rows[i - 1][0]) / (rows[i][0] - rows[i - 1][0]);
        return k * now / Conductivity(m);
    }

    /// Surface temperature of the lower (0) or upper (1) face of a block, from
    /// the temperature of the layer below it and the conductance between both.
    internal Func<double, double, double> Face(Frame frame, int face)
    {
        var edge = Edges.ElementAtOrDefault(4 + face) ?? new();
        var law = Physics?.Boundaries.FirstOrDefault(b => b.Index == PhysicsEdges().Length - 2 + face);
        double At(Variation? table, double value) => table?.Sample(value, [frame.Time])[0] ?? value;
        double air = At(law?.Temperature, edge.Value);
        if (edge.Type == Kind.Temperature) return (_, _) => air;
        double film = edge.Type == Kind.Convection ? At(law?.Film, edge.H) : 0, heat = At(law?.Flux, edge.Heat);
        if (edge.Total && heat != 0 && frame.Grid is { } g)
            heat /= g.Triangles.Where(t => g.MaterialAt(t, face == 0 ? 0 : Nz - 1) >= 0).Sum(t =>
                Math.Abs((g.Points[t[1]][0] - g.Points[t[0]][0]) * (g.Points[t[2]][1] - g.Points[t[0]][1]) -
                    (g.Points[t[1]][1] - g.Points[t[0]][1]) * (g.Points[t[2]][0] - g.Points[t[0]][0])) / 2);
        double radiation = (law?.Emissivity ?? 0) * 5.670374419e-8, sky = Math.Pow(At(law?.Surroundings, law?.Environment ?? 20) + 273.15, 4);
        return (t, conductance) =>
        {
            if (radiation == 0) return t + (heat + film * (air - t)) / (conductance + film);
            double low = -273.15, high = Math.Max(Math.Max(t, air), Math.Pow(sky, .25) - 273.15) + Math.Max(0, heat) / conductance;
            for (int i = 0; i < 60; i++)
            {
                double s = (low + high) / 2;
                if (conductance * (s - t) > heat + film * (air - s) + radiation * (sky - Math.Pow(s + 273.15, 4))) high = s; else low = s;
            }
            return (low + high) / 2;
        };
    }
    /// Readable name of a port in an energy balance, for example "Radiation, side 3 of shape 1".
    public string PortTitle(string port)
    {
        var keys = OneDimensional || Imported != null ? [] : Enumerable.Range(-1, Shapes.Length + 1).SelectMany(Keys).ToArray();
        var m = System.Text.RegularExpressions.Regex.Match(port, @"^(Convection |Radiation )?(\w+)\((-?\d+)\)$");
        if (!m.Success) return port switch { "Stored" => "Stored in the part", "Point" => "Point source", _ => port };
        int i = int.Parse(m.Groups[3].Value);
        string place = m.Groups[2].Value switch
        {
            "Side" when i < keys.Length => $"side {keys[i].Index + 1} of " + (keys[i].Shape < 0 ? "the part" : $"shape {keys[i].Shape + 1}") + (Boundary(keys[i].Shape)[keys[i].Index].Parts.Length > 1 ? $", section {keys[i].Part + 1}" : ""),
            "End" => Radial || Options.Geometry is GeometryKind.Cylinder or GeometryKind.Sphere ? i == 0 ? "inner surface" : "outer surface" : i == 0 ? "left end" : "right end",
            "Face" => i == 0 ? "lower face" : "upper face",
            "Zone" => $"zone {i}",
            "Region" => Imported != null ? $"heat in body {i + 1}" : i <= 0 ? "heat in the whole part" : $"heat in shape {i}",
            "FixedPoint" => "fixed point",
            "Line" => $"line source {i + 1}",
            "Point" => "point source",
            var other => $"{other} {i}"
        };
        string kind = m.Groups[1].Value.TrimEnd();
        return kind == "" ? char.ToUpperInvariant(place[0]) + place[1..] : $"{kind}, {place}";
    }
}
