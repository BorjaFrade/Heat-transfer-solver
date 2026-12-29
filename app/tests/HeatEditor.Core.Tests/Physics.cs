using HeatEditor.Core;
using System.Diagnostics;
using Xunit.Abstractions;

public class Physics(ITestOutputHelper log)
{
    static Plate Sample(string id = "hole") => CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", id + ".json")));
    static Plate Wall(double dx = 1) => new(10, 1, dx, Material.Steel, 20, [],
        [new(Kind.Temperature, 100), new(Kind.Temperature, 20), new(), new()], [new(0, 0), new(10, 0)]);
    static Frame Settle(Plate p, double tol = 1e-8)
    {
        var s = new Solver(p);
        for (int i = 0; i < 500000 && s.Rate >= tol; i++) s.Step();
        Assert.True(s.Rate < tol);
        return s.Snapshot();
    }
    void Check(double actual, double expected, double tolerance = 1e-6)
    {
        log.WriteLine($"actual {actual:G12}, expected {expected:G12}, error {Math.Abs(actual - expected):G5}");
        Assert.InRange(Math.Abs(actual - expected), 0, tolerance);
    }
    [Fact]
    public void Linear()
    {
        var f = Settle(Wall());
        for (int i = 0; i < 10; i++) Check(f.Temperature[i], 100 - 8 * (i + 0.5));
    }
    [Fact]
    public void Series()
    {
        var f = Settle(Wall() with { Shapes = [new(false, 5, 0, 5, 1, Material.Copper)] });
        var q = 80 / (.005 / 45 + .005 / 400);
        Check(f.Flux[0], q * .001);
        Check(f.Temperature[4] - q * .0005 / 45, 100 - q * .005 / 45);
        Check(f.Temperature[5] + q * .0005 / 400, 100 - q * .005 / 45);
    }
    [Fact]
    public void Convection()
    {
        var p = Wall();
        p.Edges[1] = new(Kind.Convection, 20, 2000);
        var f = Settle(p);
        var q = 80 / (.01 / 45 + 1.0 / 2000);
        Check(-f.Flux[1], q * .001);
        Check(f.Temperature[^1] - q * .0005 / 45, 20 + q / 2000);
    }
    double Transient(double dx)
    {
        var p = Wall(dx) with { Options = new() { Scheme = Integrator.Explicit } };
        var s = new Solver(p);
        while (s.Time < .5) s.Step();
        var t = s.Snapshot().Temperature;
        double max = 0;
        for (int i = 0; i < p.Nx; i++)
        {
            double x = (i + .5) / p.Nx, exact = 100 - 80 * x;
            for (int j = 1; j <= 100; j++)
            {
                double k = Math.PI * j;
                exact -= 160 / k * Math.Sin(k * x) * Math.Exp(-12e-6 * k * k * s.Time / .0001);
            }
            max = Math.Max(max, Math.Abs(exact - t[i]));
        }
        log.WriteLine($"dx={dx}, max error={max}");
        return max;
    }
    [Fact] public void Fourier() => Assert.True(Transient(.25) < .05);
    [Fact] public void Refinement() => Assert.True(Transient(.5) < Transient(1));
    [Fact]
    public void Conservation()
    {
        var p = Wall() with { Edges = [new(), new(), new(), new()], Shapes = [new(false, 5, 0, 5, 1, Material.Copper)] };
        double Energy(double[] t) => t.Select((x, i) => x * Solver.Capacity(p.At(i + .5, .5)) * 1e-6).Sum();
        double[] a = [100, 90, 80, 40, 30, 20, 10, 5, 2, 1];
        var s = new Solver(p, a);
        for (int i = 0; i < 1000; i++) s.Step();
        Check(Energy(s.Snapshot().Temperature), Energy(a));
    }
    [Fact] public void Balance() => Check(Settle(Wall()).Flux.Sum(), 0);
    [Fact]
    public void Maximum()
    {
        var s = new Solver(Sample("bridge") with { Options = new() { Scheme = Integrator.Explicit } });
        for (int i = 0; i < 2000; i++)
        {
            s.Step();
            if (i % 100 == 0) Assert.All(s.Snapshot().Temperature, x => Assert.InRange(x, 20, 150));
        }
    }
    [Fact]
    public void Symmetry()
    {
        var p = Wall(); p.Edges[1] = p.Edges[0];
        var s = new Solver(p);
        for (int i = 0; i < 20; i++) s.Step();
        var t = s.Snapshot().Temperature;
        for (int i = 0; i < 5; i++) Check(t[i], t[9 - i]);
    }
    [Fact]
    public void InsulatedHole()
    {
        var p = Wall() with { Shapes = [new(false, 4, 0, 1, 1, Material.Void)] };
        var f = Settle(p);
        Check(f.Temperature[3], 100); Check(f.Temperature[4], 20); Check(f.Temperature[5], 20);
        var s = new Solver(p with { Shapes = [new(false, 0, 0, 10, 1, Material.Void)] });
        s.Step(); Assert.True(s.Snapshot().Steady);
    }
    [Theory]
    [InlineData("hole", 40, 76.4, 20.7)]
    [InlineData("hole", 90, 85, 27.2)]
    [InlineData("sink", 0, 87.9, 70.7)]
    public void Regression(string id, int seconds, double a, double b)
    {
        var p = (id == "sink" ? CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "sink.json"))) : Sample(id)) with { Options = new() { Scheme = Integrator.Explicit } };
        var s = new Solver(p);
        var watch = Stopwatch.StartNew();
        if (seconds > 0) while (s.Time < seconds) s.Step();
        else { while (s.Rate >= .002 && s.Time < 500) s.Step(); Assert.True(s.Rate < .002); }
        log.WriteLine($"{id}: {s.Time} simulated seconds in {watch.Elapsed.TotalSeconds} seconds");
        var f = s.Snapshot();
        Check(f.Temperature[p.Index(p.Probes[0])], a, .2);
        Check(f.Temperature[p.Index(p.Probes[1])], b, .2);
    }
    [Fact]
    public void LayersAndHistory()
    {
        var h = new History(Sample("bridge"));
        Assert.Equal(Material.Copper, h.Current.At(1, 1));
        h.Commit(Sample()); h.Move(false); Assert.Equal(4, h.Current.Shapes.Length);
        h.Move(true); Assert.Equal(2, h.Current.Shapes.Length);
    }
    [Fact]
    public void RoundTrip()
    {
        foreach (var id in new[] { "hole", "sink", "bridge" })
        {
            var json = CaseFile.Write(Sample(id)); Assert.Equal(json, CaseFile.Write(CaseFile.Read(json)));
        }
    }
    [Theory]
    [InlineData("steel", "wood", "domain.material")]
    [InlineData("version\": 4", "version\": 5", "version")]
    [InlineData("radius\": 10", "radius\": -1", "shapes[0].radius")]
    public void Invalid(string find, string replace, string field)
    {
        var json = CaseFile.Write(Sample()).Replace(find, replace);
        Assert.Contains(field, Assert.Throws<InvalidDataException>(() => CaseFile.Read(json)).Message);
    }
    [Theory]
    [InlineData(40, 76.4, 20.7)]
    [InlineData(90, 85.0, 27.2)]
    public void AdaptiveHole(int seconds, double a, double b)
    {
        var p = CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", "hole.json"))) with
        {
            Options = new() { Scheme = Integrator.BDF2, Accuracy = Accuracy.High, FinalTime = seconds, SteadyTolerance = 0 }
        };
        using var s = new Solver(p);
        while (!s.Finished) s.Step();
        Assert.Equal(seconds, s.Time);
        var values = s.Snapshot().Temperature;
        Check(values[p.Index(p.Probes[0])], a, .2);
        Check(values[p.Index(p.Probes[1])], b, .2);
    }
}
