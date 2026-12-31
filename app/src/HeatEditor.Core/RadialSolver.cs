namespace HeatEditor.Core;

/// Picks the equations for a drawing. The user only defines the part.
public static class ThermalSolver
{
    public static IThermalSolver Create(Plate p, CancellationToken cancel = default)
    {
        if (p.Endless) throw new InvalidDataException(Plate.EndlessRule);
        if(p.Physics!=null){
            p.Physics.Validate(p);
            if(!p.OneDimensional && p.Options.Geometry is GeometryKind.Sphere or GeometryKind.Cylinder && Shells.From(p) is {} round)
                return new RadialSolver(p,round,cancel);
            if(!Supports(p,out var issue))throw new InvalidDataException(issue);
            return new PhysicsSolver(p,cancel);
        }
        if (p.UsesCells) return new Solver(p, cancel: cancel);
        if (Shells.From(p) is { } shells) return new RadialSolver(p, shells, cancel);
        if (!Supports(p, out var reason)) throw new InvalidDataException(reason);
        return new PlanarSolver(p, cancel);
    }
    public static bool Supports(Plate p, out string? reason)
    {
        reason = p.Spherical && Shells.From(p) == null ? Shells.SphereRule : null;
        return reason == null;
    }
}

/// Concentric layers of a round part, from the inside out. Lengths are in mm.
internal sealed record Shells(Position Center, double Inner, double Outer, SideKey[] Core, SideKey[] Surface, Shells.Layer[] Layers)
{
    internal const string SphereRule = "A sphere needs concentric circles, one condition per surface and no points or lines.";
    internal sealed record Layer(int Region, double From, double To, Material Material);

    /// Returns null unless the temperature can only depend on the radius.
    public static Shells? From(Plate p)
    {
        if (p.OneDimensional || p.Outline is not { Circle: true } outline || p.Points.Length > 0 || p.Layered) return null;
        double near = 1e-9 * outline.W;
        if (p.Shapes.Any(s => !s.Circle || s.FixedTemperature != null || s.W >= outline.W - near ||
            Math.Abs(s.X - outline.X) > near || Math.Abs(s.Y - outline.Y) > near)) return null;
        // The flat faces of a disk break the symmetry as soon as they exchange heat.
        if (p.Edges.Skip(4).Any(e => e.Type != Kind.Insulated || e.Heat != 0)) return null;
        if (p.Sources.Any(l => l.Region == null)) return null;
        var layers = new List<Layer>();
        double from = 0;
        foreach (double to in p.Shapes.Select(s => s.W).Append(outline.W).Order())
        {
            if (to <= from + near) continue;
            double middle = (from + to) / 2;
            int region = Array.FindLastIndex(p.Shapes, s => s.W > middle);
            var material = region < 0 ? p.Base : p.Shapes[region].Material;
            if (layers.Count > 0 && layers[^1].Region == region) layers[^1] = layers[^1] with { To = to };
            else layers.Add(new(region, from, to, material));
            from = to;
        }
        SideKey[] core = [];
        double inner = 0;
        if (layers[0].Material == Material.Void)
        {
            inner = layers.TakeWhile(l => l.Material == Material.Void).Last().To;
            layers.RemoveAll(l => l.To <= inner);
            // The last circle drawn at this radius owns the exposed surface.
            core = p.Keys(Array.FindLastIndex(p.Shapes, s => Math.Abs(s.W - inner) <= near)).ToArray();
        }
        if (layers.Count == 0 || layers.Any(l => l.Material == Material.Void)) return null;
        if (p.Sources.Any(l => l.Region >= 0 && layers.All(a => a.Region != l.Region))) return null;
        var surface = p.Keys(-1).ToArray();
        foreach (var ring in new[] { core, surface })
        {
            var edges = ring.Select(p.Get).Distinct().ToArray();
            if (edges.Length > 1 || edges.Length == 1 && ring.Length > 1 && edges[0].Total && edges[0].Heat != 0) return null;
        }
        return new(new(outline.X, outline.Y), inner, outline.W, core, surface, layers.ToArray());
    }

    /// The same part along one radius, which is what the 1D cell engine takes.
    /// Its cylinders are one metre long.
    internal Plate Line(Plate p)
    {
        double span = Outer - Inner, metres = p.Spherical ? 1 : p.ThicknessMm / 1000;
        Edge End(SideKey[] ring)
        {
            var e = ring.Length == 0 ? new Edge() : p.Get(ring[0]);
            return e.Total ? e with { Heat = e.Heat / metres } : e;
        }
        int cells = Cells(p);
        int skip = Layers[0].Region == -1 && Layers.Length == 1 ? 1 : 0;
        return new Plate(span, 1, span / cells, Layers[0].Material, p.Initial,
            Layers.Skip(skip).Select(l => new Shape(false, l.From - Inner, 0, l.To - l.From, 1, l.Material)).ToArray(),
            [End(Core), End(Surface), new(), new(), new(), new()], [])
        {
            Custom = p.Custom, Extra = p.Extra, Embedded = p.Embedded,
            Options = p.Options with { Geometry = p.Spherical ? GeometryKind.Sphere : GeometryKind.Cylinder,
                InnerRadius = Inner, Level = MeshLevel.Custom, Layers = 1, DepthMm = 0 },
            Sources = p.Sources.Select(l => new Source(l.Total ? l.Power / metres : l.Power, l.Total,
                l.Region < 0 ? -1 : Array.FindIndex(Layers, a => a.Region == l.Region) - skip)
                { Variation = l.Variation?.Scaled(l.Total ? 1 / metres : 1) }).ToArray()
        };
    }

    // Uniform cells must end at every interface, so look for a count that fits
    // all of them. More cells also reduce what is left of the mismatch.
    int Cells(Plate p)
    {
        double span = Outer - Inner;
        // Small cells limit the step of the explicit method, so follow the mesh there.
        int least = p.Options.Scheme == Integrator.Explicit ? Math.Clamp((int)Math.Ceiling(span / p.Target), 10, 100) : 100;
        int most = Math.Max(1, Math.Min(20 * least, (int)(span / .01)));
        int best = Math.Min(least, most);
        double error = double.PositiveInfinity;
        for (int n = best; n <= most; n++)
        {
            double worst = Layers.SkipLast(1).Select(l => (l.To - Inner) / span * n).Select(x => Math.Abs(x - Math.Round(x)) / n).DefaultIfEmpty().Max();
            if (worst < error * .5) { best = n; error = worst; }
            if (worst < 1e-9) break;
        }
        return best;
    }
}

/// Cylindrical or spherical conduction for parts drawn as concentric circles.
/// The field is returned on the triangles of the drawing, so views, probes and
/// exports work as for any other part.
public sealed class RadialSolver : IThermalSolver
{
    readonly Plate plate, line;
    readonly Shells shells;
    readonly double metres;
    readonly double[] radius;
    internal IThermalSolver Cells { get; }
    public GridData Grid { get; }
    public double Time => Cells.Time;
    public double StepSize => Cells.StepSize;
    public double Rate => Cells.Rate;
    public bool Finished => Cells.Finished;

    internal RadialSolver(Plate p, Shells s, CancellationToken cancel)
    {
        plate = p; shells = s; line = s.Line(p);
        metres = p.Spherical ? 1 : p.ThicknessMm / 1000;
        using (var mesh = new PlanarSolver(p.Physics==null?p:p with{Physics=null}, cancel)) Grid = mesh.Grid;
        if(p.Physics is {} physics){
            var boundaries=new List<BoundaryLaw>();
            foreach(var b in physics.Boundaries){
                if(b.Index>=Grid.Keys.Length)throw new InvalidDataException(Shells.SphereRule);
                var key=Grid.Keys[b.Index];
                int end=s.Surface.Contains(key)?1:s.Core.Contains(key)?0:-1;
                if(end<0||boundaries.Any(x=>x.Index==end))throw new InvalidDataException(Shells.SphereRule);
                boundaries.Add(b with{Index=end,Flux=b.Flux?.Scaled(line.Edges[end].Total?1/metres:1)});
            }
            line=line with{Physics=physics with{Boundaries=boundaries.ToArray()}};
        }
        radius = Grid.Points.Select(q => double.Hypot(q[0] * 1000 - s.Center.X, q[1] * 1000 - s.Center.Y)).ToArray();
        Grid.Round(s.Center, s.Inner, s.Outer);
        Cells = ThermalSolver.Create(line,cancel);
    }
    public void Step() => Cells.Step();
    public void Dispose() => Cells.Dispose();

    public Frame Snapshot() => Read(Time > 0);
    internal Frame Read(bool rates)
    {
        var f = Cells.Snapshot();
        var values = new double[radius.Length * plate.Nz];
        var profile = Profile(f.Temperature,f.Flux);
        for (int i = 0; i < radius.Length; i++) values[i] = profile(radius[i]);
        for (int z = 1; z < plate.Nz; z++) Array.Copy(values, 0, values, z * radius.Length, radius.Length);
        return f with { Temperature = values, Flux = new double[6], Grid = Grid, Balance = line.Physics!=null?f.Balance.ToDictionary(k=>k.Key,k=>k.Value*metres):rates ? Balance(f.Flux) : [] };
    }

    double Area(double r) => (plate.Spherical ? 4 * Math.PI * r * r / 1e6 : 2 * Math.PI * r / 1000);
    double Volume(double a, double b) => plate.Spherical ? 4 * Math.PI / 3 * (b * b * b - a * a * a) / 1e9 : Math.PI * (b * b - a * a) / 1e6;
    // Conduction resistance between two radii, as in the cell engine.
    double Resistance(double a, double b, double k) => plate.Spherical ? (1 / a - 1 / b) * 1000 / (4 * Math.PI * k) : Math.Log(b / a) / (2 * Math.PI * k);

    // Temperatures at cell centres and faces, joined by straight segments.
    Func<double, double> Profile(double[] t,double[] flux)
    {
        int n = t.Length;
        double dx = line.Dx, inner = shells.Inner;
        double[] k = Enumerable.Range(0, n).Select(i => line.Conductivity(line.At(line.Center(i).X, .5), 0, t[i])).ToArray();
        double Face(int i) => inner + i * dx;
        double Middle(int i) => inner + (i + .5) * dx;
        double Wall(int cell, Edge e, double r)
        {
            if(line.Physics!=null)return t[cell]+flux[cell==0?0:1]*Resistance(Math.Min(r,Middle(cell)),Math.Max(r,Middle(cell)),k[cell]);
            if (e.Type == Kind.Temperature) return e.Value;
            double conduct = 1 / Resistance(Math.Min(r, Middle(cell)), Math.Max(r, Middle(cell)), k[cell]);
            double film = e.Type == Kind.Convection ? e.H * Area(r) : 0;
            return (conduct * t[cell] + film * e.Value + (e.Total ? e.Heat : e.Heat * Area(r))) / (conduct + film);
        }
        var faces = new double[n + 1];
        // Zero slope at the centre of a solid part.
        faces[0] = inner > 0 ? Wall(0, line.Edges[0], inner) : n > 1 ? t[0] - (t[1] - t[0]) / 8 : t[0];
        faces[n] = Wall(n - 1, line.Edges[1], shells.Outer);
        for (int i = 1; i < n; i++)
        {
            double a = 1 / Resistance(Middle(i - 1), Face(i), k[i - 1]), b = 1 / Resistance(Face(i), Middle(i), k[i]);
            faces[i] = (a * t[i - 1] + b * t[i]) / (a + b);
        }
        return r =>
        {
            double x = Math.Clamp((r - inner) / dx, 0, n);
            int i = Math.Min((int)x, n - 1);
            double u = 2 * (x - i);
            return u < 1 ? faces[i] + u * (t[i] - faces[i]) : t[i] + (u - 1) * (faces[i + 1] - t[i]);
        };
    }

    // Same names and signs as the triangular solver. Positive heat enters the part.
    Dictionary<string, double> Balance(double[] flux)
    {
        var rates = new Dictionary<string, double>();
        void Surface(SideKey[] ring, double heat)
        {
            foreach (var key in ring)
            {
                var e = plate.Get(key);
                if (e.Type != Kind.Insulated || e.Heat != 0)
                    rates[$"Side({Array.IndexOf(Grid.Keys, key)})"] = heat * plate.Share(key) * metres;
            }
        }
        Surface(shells.Core, flux[0]);
        Surface(shells.Surface, flux[1]);
        double all = shells.Layers.Sum(l => Volume(l.From, l.To));
        // The line is one metre long, so its totals are per metre.
        var powers = ((Solver)Cells).Powers();
        foreach (var (source, value) in plate.Sources.Zip(powers))
            foreach (var layer in shells.Layers.Where(l => source.Region < 0 || l.Region == source.Region))
            {
                double volume = Volume(layer.From, layer.To);
                double watts = value * volume * metres / (source.Total ? source.Region < 0 ? all : volume : 1);
                string name = $"Region({layer.Region + 1})";
                rates[name] = rates.GetValueOrDefault(name) + watts;
            }
        rates["Stored"] = rates.Values.Sum();
        return rates;
    }
}

public partial record Plate
{
    /// A sphere is drawn as its section through the centre.
    public bool Spherical => Options.Geometry == GeometryKind.Sphere && Outline != null;

    /// Fraction of the side covered by one of its portions.
    internal double Share(SideKey key)
    {
        var parts = Boundary(key.Shape)[key.Index].Parts;
        return (key.Part + 1 < parts.Length ? parts[key.Part + 1].Start : 1) - parts[key.Part].Start;
    }

    /// Sphere of the given diameters in mm. Layers and conditions are kept when
    /// the drawing is already round.
    public Plate AsSphere(double outer, double inner)
    {
        double r = outer / 2, hole = inner / 2;
        bool round = Outline is { Circle: true };
        var old = round ? Outline! : new Shape(true, 0, 0, r, 0, Base);
        var circles = round ? Shapes.Where(s => s.Circle && double.Hypot(s.X - old.X, s.Y - old.Y) < 1e-6).ToArray() : [];
        var cavity = circles.Where(s => s.Material == Material.Void).MinBy(s => s.W);
        var keep = circles.Where(s => s != cavity && s.Material != Material.Void && s.W < r && s.W > hole).ToList();
        var order = keep.Select(s => Array.IndexOf(Shapes, s)).ToArray();
        if (hole > 0) keep.Add((cavity ?? new Shape(true, 0, 0, hole, 0, Material.Void)) with { W = hole });
        Position Move(Position q) => new(q.X - old.X + r, q.Y - old.Y + r);
        bool Solid(Position q) => double.Hypot(q.X - r, q.Y - r) is var d && d > hole && d < r;
        var probes = round ? Probes.Select(Move).ToArray() : [];
        bool fits = probes.Length > 0 && probes.All(Solid);
        return this with
        {
            Width = outer, Height = outer, Points = [], Thickness = 1000, PerMetre = false,
            Outline = old with { X = r, Y = r, W = r, Material = Base },
            Shapes = keep.Select(s => s with { X = r, Y = r, FromZ = null, ToZ = null, FixedTemperature = null }).ToArray(),
            Edges = Edges.Select((e, i) => i < 4 ? e : new Edge()).ToArray(),
            Sources = Sources.Where(l => l.Region == -1 || order.Contains(l.Region ?? -2))
                .Select(l => l.Region < 0 ? l : l with { Region = Array.IndexOf(order, l.Region!.Value) }).ToArray(),
            Probes = fits ? probes : [new(r + hole + .05 * (r - hole), r), new(r + hole + .95 * (r - hole), r)],
            ProbeNames = fits ? ProbeNames : ["A", "B"],
            ProbeColors = fits ? ProbeColors : ["#B02A5F", "#3986AB"],
            Options = Options with { Geometry = GeometryKind.Sphere, InnerRadius = 0, Layers = 1, DepthMm = 0 }
        };
    }

    /// Older files describe cylinders and spheres as a strip along the radius.
    /// Turn it into the drawing of the round part.
    internal Plate Rounded()
    {
        double a = Options.InnerRadius, b = a + Width;
        if (!Radial || Points.Length > 0 || 2 * b is < 1 or > 10000) return this;
        var cuts = Shapes.SelectMany(s => s.Circle ? new[] { s.X - s.W, s.X + s.W } : [s.X, s.X + s.W])
            .Where(x => x > 0 && x < Width).Append(Width).Distinct().Order();
        var layers = new List<Shells.Layer>();
        double from = 0;
        foreach (double to in cuts)
        {
            int region = Hit((from + to) / 2, Height / 2);
            var material = region < 0 ? Base : Shapes[region].Material;
            if (layers.Count > 0 && layers[^1].Region == region) layers[^1] = layers[^1] with { To = to };
            else layers.Add(new(region, from, to, material));
            from = to;
        }
        // Gaps isolate parts of the strip. Repeated regions have no single circle.
        if (layers.Any(l => l.Material == Material.Void) || layers.Select(l => l.Region).Distinct().Count() < layers.Count ||
            Sources.Any(l => l.Region == null || l.Region >= 0 && layers.All(x => x.Region != l.Region))) return this;
        Shape Circle(double r, Material m, Edge e) => new(true, b, b, r, 0, m) { Path = [new(0, new(r, 0), 360, [new(0, e)])] };
        var inward = layers.AsEnumerable().Reverse().ToArray();
        double Content(double r) => Options.Geometry == GeometryKind.Sphere ? 4 * Math.PI / 3 * r * r * r / 1e9 : Math.PI * r * r / 1e6;
        IEnumerable<Source> Convert(Source l)
        {
            int i = Array.FindIndex(inward, x => x.Region == l.Region);
            if (l.Region < 0 || i > 0) return [l.Region < 0 ? l : l with { Region = i - 1 }];
            // The outer layer is the base of the drawing, whose sources heat the
            // whole part. Cancel that heat in the layers inside it.
            double q = l.Total ? l.Power / (Content(a + inward[0].To) - Content(a + inward[0].From)) : l.Power;
            return Enumerable.Range(-1, inward.Length).Select(j => new Source(j < 0 ? q : -q, false, j));
        }
        var shapes = inward.Skip(1).Select(l => Circle(a + l.To, l.Material, new())).ToList();
        if (a > 0) shapes.Add(Circle(a, Material.Void, Edges[0]));
        return this with
        {
            Width = 2 * b, Height = 2 * b, Cell = b / 6, Base = inward[0].Material, Thickness = 1000, PerMetre = false, Refinement = new(),
            Outline = Circle(b, inward[0].Material, Edges[1]), Shapes = shapes.ToArray(),
            Edges = Enumerable.Range(0, 6).Select(_ => new Edge()).ToArray(),
            Probes = Probes.Select(q => new Position(b + a + q.X, b)).ToArray(),
            Sources = Sources.SelectMany(Convert).ToArray(),
            Options = Options with { Geometry = Options.Geometry == GeometryKind.Sphere ? GeometryKind.Sphere : GeometryKind.Plate,
                Level = MeshLevel.Normal, InnerRadius = 0 }
        };
    }
}
