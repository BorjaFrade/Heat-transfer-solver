using HeatEditor.Core;
using Xunit.Abstractions;
using System.Diagnostics;

public class IntegratorTests(ITestOutputHelper log)
{
    static Plate Read(string id) => CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", id + ".json")));

    Frame Run(Plate p, Integrator method, double dt, Frame? reference = null)
    {
        var clock = Stopwatch.StartNew();
        using var s = new PlanarSolver(p with { Options = p.Options with {
            Scheme = method, FinalTime = 1, SteadyTolerance = 0, Accuracy = Accuracy.High, Dt = dt } });
        int steps = 0;
        while (!s.Finished && steps < 100000) { s.Step(); steps++; }
        Assert.Equal(1, s.Time);
        var f = s.Snapshot();
        clock.Stop();
        if (reference != null)
        {
            double error = f.Temperature.Zip(reference.Temperature,(a,b)=>Math.Abs(a-b)).Max();
            log.WriteLine($"{method} {f.Temperature.Length} {error:G5} {steps} {f.Factorizations} {clock.Elapsed.TotalMilliseconds:F3} {f.PeakLocalError:G5}");
            Assert.True(double.IsFinite(error));
            if (method == Integrator.BDF2) Assert.True(error < .02);
            Assert.True(f.PeakLocalError <= .02);
        }
        return f;
    }

    [Theory]
    [InlineData("chip",1)]
    [InlineData("heater",1)]
    [InlineData("bracket",1)]
    [InlineData("heater",4)]
    public void Compare(string id,int layers)
    {
        var p = Read(id);
        if (layers > 1) p = p with { Options = p.Options with { Geometry = GeometryKind.Block, Layers = layers, DepthMm = p.Thickness } };
        var reference = Run(p, Integrator.BDF3,1d/2048);
        foreach (var method in Enum.GetValues<Integrator>()) Run(p,method,0,reference);
    }

    [Fact]
    public void HighContrast()
    {
        var chip = Read("chip");
        var p = chip with { Base = Material.Custom, Custom = new("Insulator",.2,1000,1500),
            Options = chip.Options with { Level = MeshLevel.Custom }, Cell = 1 };
        var reference = Run(p,Integrator.BDF3,1d/2048);
        foreach (var method in new[]{Integrator.BDF2,Integrator.BDF3})
            Assert.True(Run(p,method,0,reference).PeakLocalError > 0);
    }

    [Fact]
    public void OvershootSurvivesUntilSnapshot()
    {
        var p = new Plate(10,10,1,Material.Steel,100,[],
            [new(Kind.Temperature,0),new(Kind.Temperature,0),new(),new(),new(),new()],[])
            { Options = new() { Dt = 100, Scheme = Integrator.BDF2 } };
        using var solver = new PlanarSolver(p);
        for (int i=0; i<10; i++) solver.Step();
        Assert.True(solver.Snapshot().OutsideRange);
    }
}
