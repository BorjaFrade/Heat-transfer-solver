using HeatEditor.Core;
using static System.Math;

public class PhysicsTests(Xunit.Abstractions.ITestOutputHelper log)
{
    static Plate Bar(int n = 10) => new(100, 10, 100.0 / n, Material.Steel, 20, [],
        [new(), new(), new(), new(), new(), new()], [new(50, 5)])
    { Options = new() { Geometry = GeometryKind.Bar, FinalTime = 2, Dt = .3, SteadyTolerance = 0 }, Physics = new([]) };
    static Variation Table(params double[][] rows) => new(VariationKind.Table) { Points = rows };
    static Frame Run(Plate p)
    {
        using var s = ThermalSolver.Create(p);
        for (int i = 0; i < 100000 && !s.Finished; i++) s.Step();
        Assert.True(s.Finished);
        return s.Snapshot();
    }

    [Theory]
    [InlineData(Integrator.BDF2)]
    [InlineData(Integrator.BDF3)]
    public void Jump(Integrator scheme)
    {
        var p = Bar();
        p = p with { Physics = new([new(0, Table([0, 20], [1, 20], [1, 100], [2, 100]))]), Options = p.Options with { Scheme = scheme } };
        p.Edges[0] = new(Kind.Temperature);
        using var s = ThermalSolver.Create(CaseFile.Read(CaseFile.Write(p)));
        while (s.Time < 1) s.Step();
        Assert.Equal(1, s.Time, 12);
        Assert.Equal(20, s.Snapshot().Temperature[0], 10);
        double last = 20;
        while (!s.Finished)
        {
            s.Step(); var f = s.Snapshot();
            Assert.InRange(f.Temperature[0], last, 100);
            last = f.Temperature[0];
            Assert.InRange(Abs(f.Balance.Values.Sum() - 2 * f.Balance["Stored"]), 0, 1e-5);
        }
        Assert.True(last > 20);
    }

    [Fact]
    public void PeriodicBar()
    {
        const double period = 10, omega = 2 * PI / period;
        double delta = Sqrt(2 * 45 / 3.75e6 / omega);
        var p = Bar(400);
        p.Edges[0] = new(Kind.Temperature);
        var v = Table(Enumerable.Range(0, 201).Select(i => new[] { i * .05, 20 + Sin(i * omega * .05) }).ToArray()) with { Repeat = true };
        using var s = ThermalSolver.Create(p with { Physics = new([new(0, v)]), Options = p.Options with { Dt = .05, FinalTime = 100 } });
        double x = 0, y = 0;
        while (!s.Finished)
        {
            s.Step();
            if (s.Time > 90.00001)
            {
                double t = s.Snapshot().Temperature[24] - 20;
                x += t * Sin(s.Time * omega) / 100; y -= t * Cos(s.Time * omega) / 100;
            }
        }
        double lag = .006125 / delta, err = Abs(Sqrt(x * x + y * y) * Exp(lag) - 1);
        log.WriteLine($"Amplitude {err:E4}, phase {Atan2(y, x) - lag:E4}");
        Assert.True(err < .01); Assert.True(Abs(Atan2(y, x) - lag) < .01);
    }

    [Fact]
    public void FilmChanges()
    {
        var p = Bar(20);
        p.Edges[0] = new(Kind.Convection, 80);
        foreach (var method in new[] { LinearMethod.Cholesky, LinearMethod.CG })
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var f = Run(p with { Options = p.Options with { Method = method, Dt = .001 }, Physics = new([new(0, Film: Table([0, 10], [2, 100]))]) });
            log.WriteLine($"{method} {timer.Elapsed.TotalMilliseconds} ms");
            Assert.True(f.Temperature[0] > 20);
        }
    }

    [Theory]
    [InlineData(GeometryKind.Bar)]
    [InlineData(GeometryKind.Plate)]
    public void ContactWall(GeometryKind kind)
    {
        const double rc = .002;
        var p = Bar(20);
        p.Edges[0] = new(Kind.Temperature, 100); p.Edges[1] = new(Kind.Temperature, 0);
        p = p with
        {
            Shapes = [new(false, 50, 0, 50, 10, Material.Copper)],
            Thickness = 10,
            Options = p.Options with { Geometry = kind },
            Physics = new([], Contacts: [new(0, 1, rc)])
        };
        var f = Equilibrium.Solve(p);
        double q = 100 / (.05 / 45 + rc + .05 / 400);
        double flux = f.Balance.Values.Max() / (kind == GeometryKind.Bar ? 1 : .0001);
        log.WriteLine($"Contact {kind} {flux / q - 1:E5}");
        Assert.True(Abs(flux / q - 1) < 1e-6);
        if (f.Grid is { } grid)
        {
            var t = grid.Points.Select((pt, i) => (pt, i)).Where(x => Abs(x.pt[0] - .05) < 1e-9).Select(x => f.Temperature[x.i]).ToArray();
            Assert.True(Abs((t.Max() - t.Min()) / (q * rc) - 1) < 1e-6);
        }
        else Assert.True(Abs((f.Temperature[9] - f.Temperature[10]) / q - .0025 / 45 - .0025 / 400 - rc) < 1e-9);
    }

    [Fact]
    public void DirectionalPlate()
    {
        double Flux(bool vertical, double x, double y)
        {
            var p = Bar() with
            {
                Height = 100,
                Thickness = 10,
                Options = new() { Geometry = GeometryKind.Plate },
                Physics = new([], Axes: new() { [0] = [x, y, 45] })
            };
            p.Edges[vertical ? 2 : 0] = new(Kind.Temperature, 100);
            p.Edges[vertical ? 3 : 1] = new(Kind.Temperature, 0);
            return Equilibrium.Solve(p).Balance.Values.Max();
        }
        double a = Flux(false, 25, 5), b = Flux(true, 25, 5), c = Flux(true, 5, 25);
        log.WriteLine($"Directional flux {a:G15} {b:G15} {c:G15}");
        Assert.Equal(25, a, 8); Assert.Equal(5, b, 8); Assert.Equal(a, c, 8);
        Assert.Throws<InvalidDataException>(() => new ThermalPhysics([], Axes: new() { [0] = [1, 2, 3] }).Validate(Bar() with { Options = new() { Geometry = GeometryKind.Sphere } }));
    }
    [Theory]
    [InlineData(1.0)]
    [InlineData(.01)]
    public void Enthalpy(double dt)
    {
        var p = Bar(1);
        p = p with
        {
            Sources = [new(7854 * 4000, Region: -1)],
            Physics = new([], Properties: new() { [0] = new(C: [[0, 400], [200, 800]]) }),
            Options = p.Options with { Dt = dt }
        };
        var f = Run(p);
        double exact = Sqrt(220 * 220 + 80000) - 200;
        log.WriteLine($"Enthalpy dt {dt} error {f.Temperature[0] - exact:E5}");
        Assert.Equal(exact, f.Temperature[0], 8);
        Assert.Equal(7854 * 4000, f.Balance["Stored"], 2);
        var semi = Run(p with { Options = p.Options with { Scheme = Integrator.SemiImplicit } });
        Assert.True(semi.Balance["Stored"] > 7854 * 4000);
        var bad = p with { Physics = p.Physics! with { IterationLimit = 1 } };
        Assert.Contains("did not converge", Assert.Throws<ArithmeticException>(() => Run(bad)).Message);
    }
    [Fact]
    public void Kirchhoff()
    {
        double Error(int n)
        {
            var p = Bar(n);
            p.Edges[0] = new(Kind.Temperature, 100); p.Edges[1] = new(Kind.Temperature, 0);
            var f = Equilibrium.Solve(p with { Physics = new([], Properties: new() { [0] = new(K: [[0, 10], [100, 20]]) }) });
            double err = f.Temperature.Select((v, i) => Abs(v - (Sqrt(10000 + 30000 * (1 - (i + .5) / n)) - 100))).Max();
            log.WriteLine($"Kirchhoff n={n} Linf {err:E4} flux {f.Balance.Values.Max():G12}");
            Assert.True(Abs(f.Balance.Values.Max() / 15000 - 1) < .01);
            return err;
        }
        Assert.InRange(Error(20) / Error(40), 3.5, 4.5);
    }
    [Theory]
    [InlineData(Integrator.Explicit, -9.01)]
    [InlineData(Integrator.SemiImplicit, -1.60)]
    [InlineData(Integrator.Implicit, 8.34)]
    public void Cooling(Integrator method, double reference)
    {
        const double env = 300, ti = 1000;
        double Primitive(double t) => Log(Abs((env + t) / (env - t))) + 2 * Atan(t / env);
        double exact = Root(t => 600 - 20000 / (4 * .9 * 5.670374419e-8 * Pow(env, 3)) * (Primitive(t) - Primitive(ti)), 301, 1000);
        Assert.Equal(569.677, exact, 3);
        double Error(int n)
        {
            var p = Bar(1) with
            {
                Width = 1,
                Cell = 1,
                Base = Material.Custom,
                Custom = new("Lumped", 1e6, 10000, 2000),
                Initial = ti - 273.15,
                Physics = new([new(0, Emissivity: .9, Environment: env - 273.15)]),
                Options = new() { Geometry = GeometryKind.Bar, FinalTime = 600, Dt = 600.0 / n, SteadyTolerance = 0, Scheme = method }
            };
            return Run(p).Temperature[0] + 273.15 - exact;
        }
        double error = Error(20), order = Log2(Abs(Error(80) / Error(160)));
        log.WriteLine($"Cooling {method} exact {exact:G12} error {error:G8} order {order:F5}");
        Assert.True(Abs(error - reference) < .01);
        Assert.InRange(order, .95, 1.05);
    }
    static double Root(Func<double, double> f, double lo, double hi)
    {
        for (int i = 0; i < 100; i++)
        {
            double mid = (lo + hi) / 2;
            if (f(mid) > 0) hi = mid; else lo = mid;
        }
        return (lo + hi) / 2;
    }
    // A small body at 1000 K radiates to 300 K for 600 s.
    static double CoolingError(Integrator method, double dt, Accuracy accuracy, out int steps)
    {
        var p = Bar(1) with
        {
            Width = 1,
            Cell = 1,
            Base = Material.Custom,
            Custom = new("Lumped", 1e6, 10000, 2000),
            Initial = 726.85,
            Physics = new([new(0, Emissivity: .9, Environment: 26.85)]),
            Options = new() { Geometry = GeometryKind.Bar, FinalTime = 600, Dt = dt, SteadyTolerance = 0, Scheme = method, Accuracy = accuracy }
        };
        using var s = ThermalSolver.Create(p);
        for (steps = 0; !s.Finished; steps++) s.Step();
        return s.Snapshot().Temperature[0] + 273.15 - 569.677025503;
    }
    [Theory]
    [InlineData(Integrator.Explicit)]
    [InlineData(Integrator.Implicit)]
    [InlineData(Integrator.SemiImplicit)]
    [InlineData(Integrator.BDF2)]
    [InlineData(Integrator.BDF3)]
    public void CoolingConvergesWithShortSteps(Integrator method)
    {
        double[] errors = new[] { 20, 200, 2000, 20000, 200000 }.Select(n =>
        {
            double error = CoolingError(method, 600.0 / n, Accuracy.Normal, out _);
            log.WriteLine($"{method} {n} steps, error {error:E3} K");
            return Abs(error);
        }).ToArray();
        bool first = method is not (Integrator.BDF2 or Integrator.BDF3);
        // Ten times more steps leave a tenth of a first-order error.
        if (first) Assert.All(errors.Zip(errors.Skip(1)), e => Assert.InRange(e.First / e.Second, 9, 11));
        else Assert.True(errors[2] < 1e-4);
        Assert.True(errors[4] < (first ? 1e-3 : 1e-5));
    }
    [Theory]
    [InlineData(Integrator.Explicit, 2.5)]
    [InlineData(Integrator.Implicit, 2.5)]
    [InlineData(Integrator.SemiImplicit, .5)]
    [InlineData(Integrator.BDF2, .1)]
    [InlineData(Integrator.BDF3, .01)]
    public void AutomaticStepsMeetTheAccuracy(Integrator method, double limit)
    {
        double normal = CoolingError(method, 0, Accuracy.Normal, out int few), high = CoolingError(method, 0, Accuracy.High, out int many);
        log.WriteLine($"{method} automatic, {few} steps {normal:E3} K, high accuracy {many} steps {high:E3} K");
        Assert.True(Abs(normal) < limit);
        Assert.True(Abs(high) < Abs(normal) / 2);
        Assert.InRange(many, few, 400);
    }
    // Reference values from app/docs/validation/hot_slab.py.
    [Fact]
    public void HotSlab()
    {
        double[] reference = [727.1655743, 783.9056386, 810.5359725];
        double Error(int cells, double dt)
        {
            var p = Bar(cells) with
            {
                Base = Material.Custom,
                Custom = new("Hot", 50, 7850, 450),
                Initial = 1000,
                Probes = [],
                Physics = new([new(0, Emissivity: .8, Environment: 20)], Properties: new() { [(int)Material.Custom] = new([[0, 50], [1000, 25]], [[0, 450], [1000, 850]]) }),
                Options = new() { Geometry = GeometryKind.Bar, FinalTime = 1800, Dt = dt, SteadyTolerance = 0 }
            };
            p.Edges[0] = new(Kind.Convection, 20, 25);
            var t = Run(p).Temperature;
            double error = reference.Select((r, i) => Abs(t[(int)((10 + 40 * i) / 100.0 * cells)] - r)).Max();
            log.WriteLine($"Hot wall, {cells} cells, {(dt > 0 ? $"{dt} s" : "automatic")} steps, error {error:E3} K");
            return error;
        }
        double coarse = Error(15, 1), middle = Error(45, 1), fine = Error(135, 1);
        Assert.InRange(coarse / middle, 8, 10);
        Assert.InRange(middle / fine, 7, 10);
        Assert.True(middle < .02);
        Assert.True(fine < .002);
        Assert.True(Error(135, 0) < .05);
    }
    [Theory]
    [InlineData(0)]
    [InlineData(80)]
    public void WallSurface(double film)
    {
        var p = Bar(1) with
        {
            Base = Material.Custom,
            Custom = new("Wall", 1, 1000, 1000),
            Physics = new([new(1, Emissivity: .9, Environment: 26.85)])
        };
        p.Edges[0] = new(Kind.Temperature, 726.85);
        if (film > 0) p.Edges[1] = new(Kind.Convection, 26.85, film);
        var f = Equilibrium.Solve(p);
        double exact = Root(t => .9 * 5.670374419e-8 * (Pow(t, 4) - Pow(300, 4)) + film * (t - 300) - 10 * (1000 - t), 300, 1000);
        double surface = 2 * (f.Temperature[0] + 273.15) - 1000;
        log.WriteLine($"Wall film {film} surface error {surface - exact:E5}");
        Assert.Equal(exact, surface, 7);
        Assert.True(Abs(f.Balance.Values.Sum()) < 1e-6);
    }

    [Fact]
    public void MixedBalance()
    {
        var p = Bar(20);
        p.Edges[0] = new(Kind.Convection, 80, 40);
        var physics = new ThermalPhysics([new(0, Film: Table([0, 40], [2, 100]), Emissivity: .8, Environment: 200), new(1, Flux: Table([0, 200], [2, 500]))],
            Contacts: [new(0, 1, .003)], Axes: new() { [1] = [100, 50, 200] }, Properties: new() { [0] = new([[0, 40], [200, 70]], [[0, 400], [200, 600]]) });
        using var s = ThermalSolver.Create(p with { Physics = physics, Shapes = [new(false, 50, 0, 50, 10, Material.Copper)], Sources = [new(100, Region: -1)] });
        double peak = 0;
        while (!s.Finished)
        {
            s.Step(); var b = s.Snapshot().Balance;
            Assert.Contains(b.Keys, k => k.StartsWith("Convection"));
            Assert.Contains(b.Keys, k => k.StartsWith("Radiation"));
            peak = Max(peak, Abs(b.Values.Sum() - 2 * b["Stored"]));
        }
        log.WriteLine($"Combined residual {peak:E6} W");
        Assert.True(peak < 1e-6);
    }
    [Fact]
    public void ArchiveAndTables()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", name));
        var old = CaseFile.Read(Read("bar.json"));
        Assert.Null(old.Physics);
        var cycle = CaseFile.Read(Read("thermal-cycle.json"));
        Assert.Equal(Variation.Parse(Read("thermal-cycle.csv")), cycle.Physics!.Boundaries[0].Temperature!.Points);
        var frame = Equilibrium.Solve(cycle);
        Assert.Equal(10, frame.Time);
        Assert.True(frame.Temperature[0] > 190);
        var hot = CaseFile.Read(Read("radiative-plate.json"));
        var result = Run(hot);
        Assert.Contains(result.Balance.Keys, k => k.StartsWith("Radiation"));
        Assert.True(result.Iterations > 1);
        Assert.InRange(result.Temperature.Max(), 25, 399);
        Assert.Throws<InvalidDataException>(() => Variation.Parse("5,3\n2,1", true));
        foreach (var bad in new ThermalPhysics[]{
            new([new(0,Emissivity:1.01)]),new([new(0,Environment:-274)]),
            new([new(0,Table([0,5],[1,-300]))]),new([new(0,Table())]),
            new([],Properties:new(){[0]=new([[0,1],[0,2]])}),
            new([],Properties:new(){[0]=new(C:[[0,0]])}),
            new([],Axes:new(){[0]=[1,-1,1]})})
            Assert.Throws<InvalidDataException>(() => CaseFile.Read(CaseFile.Write(old with { Physics = bad })));
    }
    [Theory]
    [InlineData(Integrator.BDF2)]
    [InlineData(Integrator.BDF3)]
    public void BdfOrder(Integrator method)
    {
        double Error(int n)
        {
            var p = Bar(1) with
            {
                Width = 1,
                Cell = 1,
                Base = Material.Custom,
                Custom = new("Lumped", 1e6, 10000, 2000),
                Initial = 726.85,
                Physics = new([new(0, Emissivity: .9, Environment: 26.85)]),
                Options = new() { Geometry = GeometryKind.Bar, FinalTime = 600, Dt = 600.0 / n, SteadyTolerance = 0, Scheme = method }
            };
            return Run(p).Temperature[0] + 273.15 - 569.677025503;
        }
        double e = Error(160), fine = Error(320);
        double order = Log2(Abs(e / fine));
        log.WriteLine($"BDF {method} {e:E6} {fine:E6} order {order:F5}");
        Assert.InRange(order, (int)method - .2, (int)method + .2);
    }
}
