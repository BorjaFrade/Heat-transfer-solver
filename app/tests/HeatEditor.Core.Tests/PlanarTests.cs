using HeatEditor.Core;

public class PlanarTests
{
    static Plate Plate() => new(100, 50, 1, Material.Steel, 20, [new(true, 50, 25, 4, 0, Material.Void)], Enumerable.Repeat(new Edge(), 6).ToArray(), []);
    [Fact]
    public void SplitAndMoveKeepSideConditions()
    {
        var p = Plate();
        var key = new SideKey(0, 0, 0);
        var q = p.ChangeSides([key], (_, _) => new(Kind.Convection, 50, 100, -8, true)).Split(key);
        q = q.ChangeRegion(0, q.Region(0) with { X = 40 });
        Assert.Equal(-4, q.Get(key).Heat);
        Assert.Equal(-4, q.Get(key with { Part = 1 }).Heat);
        Assert.Equal(0, p.Get(key).Heat);
        var all = q.ChangeSides(q.Keys(0), (_, e) => e with { Type = Kind.Temperature });
        Assert.All(all.Keys(0), k => Assert.Equal(0, all.Get(k).Heat));
    }
    [Fact]
    public void TotalSourcesAndDepthFractions()
    {
        var plate = Plate() with
        {
            Shapes = [],
            Options = new() { Geometry = GeometryKind.Block, Layers = 4, DepthMm = 4 },
            Sources = [new(5, Region: -1), new(-2, A: new(30, 10), B: new(70, 10), From: .5, To: 2.5), new(1, A: new(50, 20), From: 2, To: 3)]
        };
        using var solver = new PlanarSolver(plate);
        Assert.True(solver.Grid.Unbounded);
        solver.Step();
        var f = solver.Snapshot();
        Assert.Equal(4, f.Balance["Stored"], 7);
        Assert.Equal(-2, f.Balance["Line(1)"], 8);
        Assert.NotNull(solver.Grid.Probe(new(50, 20), 2));
    }
    [Theory]
    [InlineData(GeometryKind.Bar)]
    [InlineData(GeometryKind.Cylinder)]
    [InlineData(GeometryKind.Sphere)]
    public void ZoneAndEndHeat(GeometryKind geometry)
    {
        var p = Plate() with { Shapes = [], Options = new() { Geometry = geometry, InnerRadius = 5, Scheme = Integrator.Explicit }, Sources = [new(5, Region: -1)] };
        p.Edges[1] = new(Heat: 2, Total: true);
        using var s = new Solver(p); s.Step();
        var f = s.Snapshot();
        Assert.Equal(2, f.Flux[1], 9); Assert.True(f.Temperature.All(t => t > 20));
    }
    [Fact]
    public void CoincidentSolidInheritsExteriorUntilEdited()
    {
        var p = CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", "bridge.json")));
        using var s = new PlanarSolver(p);
        s.Step(); var t = s.Snapshot().Temperature;
        Assert.Equal(150, t.Max(), 7); Assert.Equal(20, t.Min(), 7);
        Assert.True(s.Rate > 0);
    }
    static Plate Read(string folder, string id) => CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, folder, id + ".json")));

    [Theory]
    [InlineData("hole")]
    [InlineData("v3-hole")]
    public void OriginalHoleCasesReachReferenceProbes(string id)
    {
        var p = Read("Fixtures", id);
        Assert.Equal(1000, p.Thickness);
        Assert.All(p.Keys(0), key => Assert.Equal(Kind.Insulated, p.Get(key).Type));
        foreach (var (time, a, b) in new[] { (40, 76.4, 20.7), (90, 85.0, 27.2) })
        {
            var next = p with { Options = p.Options with { FinalTime = time, SteadyTolerance = 0, Accuracy = Accuracy.High } };
            var loaded = CaseFile.Read(CaseFile.Write(next));
            using var s = new PlanarSolver(loaded);
            while (!s.Finished) s.Step();
            var f = s.Snapshot();
            Assert.InRange(Math.Abs(s.Grid.Probe(p.Probes[0], 0)!(f.Temperature) - a), 0, .5);
            Assert.InRange(Math.Abs(s.Grid.Probe(p.Probes[1], 0)!(f.Temperature) - b), 0, .5);
        }
    }

    [Theory]
    [InlineData("bracket", 5)]
    [InlineData("heater", 12)]
    [InlineData("chip", 5)]
    public void PortableExamplesUseRealMesh(string id, double power)
    {
        var json = CaseFile.Write(Read("examples", id));
        var p = CaseFile.Read(json);
        Assert.Equal(json, CaseFile.Write(p));
        Assert.DoesNotContain("triangles", json);
        using var s = new PlanarSolver(p);
        s.Step(); var f = s.Snapshot();
        Assert.False(s.Grid.Unbounded);
        Assert.Equal(power, f.Balance.Where(k => k.Key != "Stored" && k.Value > 0).Sum(k => k.Value), 5);
    }
    [Theory]
    [InlineData(MeshLevel.Normal, .01, .3)]
    [InlineData(MeshLevel.Fine, .005, .15)]
    public void HeatSinkWithExposedWalls(MeshLevel level, double tolerance, double probe)
    {
        var legacy = Read("Fixtures", "sink");
        Assert.All(legacy.Keys(0), k => Assert.Equal(Kind.Insulated, legacy.Get(k).Type));
        var p = Read("examples", "sink");
        using var s = new PlanarSolver(p with { Options = p.Options with { Level = level, SteadyTolerance = 1e-8 } });
        for (int i = 0; i < 2000 && !s.Finished; i++) s.Step();
        Assert.True(s.Finished);
        var f = s.Snapshot();
        Assert.InRange(Math.Abs(f.Balance["Side(2)"] / 27040 - 1), 0, tolerance);
        Assert.InRange(Math.Abs(s.Grid.Probe(p.Probes[0], 0)!(f.Temperature) - 79.11), 0, probe);
        Assert.InRange(Math.Abs(s.Grid.Probe(p.Probes[1], 0)!(f.Temperature) - 37.37), 0, probe);
    }

    [Fact]
    public void ArcsSpansAndDepthSurviveV4()
    {
        var p = Plate().Split(new(0, 0, 0));
        var shape = Shape.Polygon([new(0, 0), new(100, 0), new(100, 50), new(0, 50)], Material.Steel);
        shape.Path![1] = shape.Path[1] with { Sweep = -15, Spacing = 2 };
        p = p with { Outline = shape, Thickness = 3, Snap = .5, Refinement = new(.15, 48, 4), Sources = [new(-3, A: new(10, 10))] };
        string saved = CaseFile.Write(p); var loaded = CaseFile.Read(saved);
        Assert.Equal(saved, CaseFile.Write(loaded));
        Assert.Equal(2, loaded.Keys(0).Count());
        Assert.Equal(-15, loaded.Boundary(-1)[1].Sweep);
        using var s = new PlanarSolver(loaded); s.Step();
        Assert.Equal(-3, s.Snapshot().Balance["Stored"], 7);
    }
    [Fact]
    public void WholePartPowerIncludesInsertsAndExcludesHoles()
    {
        var p = Read("Fixtures", "hole") with { Sources = [new(7, Region: -1)], Edges = [new(), new(), new(), new(), new(), new()] };
        using var s = new PlanarSolver(p);
        s.Step(); var b = s.Snapshot().Balance;
        Assert.True(b["Region(2)"] > 0);
        Assert.Equal(7, b["Region(0)"] + b["Region(2)"], 8);
        Assert.Equal(7, b["Stored"], 7);
    }
}
