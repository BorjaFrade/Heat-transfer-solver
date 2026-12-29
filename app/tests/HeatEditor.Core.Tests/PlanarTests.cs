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
        var plate=Plate() with { Shapes=[],Options=new(){Geometry=GeometryKind.Block,Layers=4,DepthMm=4},
            Sources=[new(5,Region:-1),new(-2,A:new(30,10),B:new(70,10),From:.5,To:2.5),new(1,A:new(50,20),From:2,To:3)]};
        using var solver=new PlanarSolver(plate);
        Assert.True(solver.Grid.Unbounded);
        solver.Step();
        var f=solver.Snapshot();
        Assert.Equal(4,f.Balance["Stored"],7);
        Assert.Equal(-2,f.Balance["Line(1)"],8);
        Assert.NotNull(solver.Grid.Probe(new(50,20),2));
    }
    [Theory]
    [InlineData(GeometryKind.Bar)]
    [InlineData(GeometryKind.Cylinder)]
    [InlineData(GeometryKind.Sphere)]
    public void ZoneAndEndHeat(GeometryKind geometry)
    {
        var p=Plate() with {Shapes=[],Options=new(){Geometry=geometry,InnerRadius=5,Scheme=Integrator.Explicit},Sources=[new(5,Region:-1)]};
        p.Edges[1]=new(Heat:2,Total:true);
        using var s=new Solver(p);s.Step();
        var f=s.Snapshot();
        Assert.Equal(2,f.Flux[1],9);Assert.True(f.Temperature.All(t=>t>20));
    }
    [Fact]
    public void CoincidentSolidInheritsExteriorUntilEdited()
    {
        var p=CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"examples","bridge.json")));
        using var s=new PlanarSolver(p);
        s.Step();var t=s.Snapshot().Temperature;
        Assert.Equal(150,t.Max(),7);Assert.Equal(20,t.Min(),7);
        Assert.True(s.Rate>0);
    }
}
