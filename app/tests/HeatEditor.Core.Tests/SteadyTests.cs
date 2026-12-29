using HeatEditor.Core;
using Xunit.Abstractions;

public class SteadyTests(ITestOutputHelper log)
{
    [Theory]
    [InlineData("heater")]
    [InlineData("chip")]
    [InlineData("bracket")]
    public void CompareWithTransient(string id)
    {
        var p = CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", id+".json")));
        var direct = Equilibrium.Solve(p);
        Assert.Equal(0, direct.Time);
        double imbalance = Math.Abs(direct.Balance.Values.Sum()) / direct.Balance.Values.Sum(Math.Abs);
        using var solver = new PlanarSolver(p with { Options = p.Options with {
            Scheme = Integrator.Implicit, Dt = 100, FinalTime = 0, SteadyTolerance = 1e-10 } });
        for (int i=0; i<10000 && !solver.Finished; i++) solver.Step();
        Assert.True(solver.Finished);
        double error = solver.Snapshot().Temperature.Zip(direct.Temperature, (a,b) => Math.Abs(a-b)).Max();
        log.WriteLine($"Difference {error:G5}, imbalance {imbalance:G5}");
        Assert.True(imbalance < 1e-6);
        Assert.True(error < 1e-5);
    }

    [Fact]
    public void SeparateComponentsNeedSeparateReferences()
    {
        var p = new Plate(40,40,2,Material.Steel,0,[new(false,18,0,4,40,Material.Void)],
            [new(Kind.Temperature,10),new(),new(),new(),new(),new()],[]);
        Assert.Contains("node", Assert.Throws<InvalidDataException>(() => Equilibrium.Solve(p)).Message);
        p.Edges[1] = new(Kind.Convection,30);
        var f = Equilibrium.Solve(p);
        Assert.Equal(10,f.Temperature.Min(),6);
        Assert.Equal(30,f.Temperature.Max(),6);
    }

    [Fact]
    public void Bar()
    {
        var p = new Plate(40,40,2,Material.Steel,0,[],
            [new(Kind.Temperature,0),new(Kind.Temperature,40),new(),new(),new(),new()],[])
            { Options = new() { Geometry = GeometryKind.Bar } };
        Assert.Equal(1, Equilibrium.Solve(p).Temperature[0],8);
    }

    [Theory]
    [InlineData(4,4)]
    [InlineData(10,3)]
    [InlineData(20,2)]
    [InlineData(3,8)]
    [InlineData(2,10)]
    public void Block(int spacing,int layers)
    {
        var p = new Plate(40,40,spacing,Material.Steel,0,[],
            [new(Kind.Temperature,0),new(Kind.Temperature,40),new(),new(),new(),new()],[])
            { Options = new() { Geometry = GeometryKind.Block, DepthMm = 40, Layers = layers } };
        Frame Solve(LinearMethod method)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int stage=0;
            var f = Equilibrium.Solve(p, progress:n=>stage=n, method:method);
            log.WriteLine($"{method} {f.Temperature.Length} nodes {clock.Elapsed.TotalMilliseconds:F3} ms {stage-2} iterations");
            return f;
        }
        var a = Solve(LinearMethod.Cholesky);
        var b = Solve(LinearMethod.CG);
        Assert.True(a.Temperature.Zip(b.Temperature,(x,y)=>Math.Abs(x-y)).Max() < 1e-6);
    }
}
