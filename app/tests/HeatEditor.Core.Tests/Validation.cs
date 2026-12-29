using HeatEditor.Core;
using Xunit.Abstractions;

public class Validation(ITestOutputHelper log)
{
    static Plate Square(int layers, MeshLevel level, double top = 1)
    {
        var edges = Enumerable.Range(0, 6).Select(i => i >= 4 && layers == 1
            ? new Edge() : new Edge(Kind.Temperature, i == 2 ? top : 0)).ToArray();
        return new Plate(80, 80, 4, Material.Steel, 0, [], edges, [new(40, 40, 40)])
        {
            Options = new()
            {
                Geometry = layers == 1 ? GeometryKind.Plate : GeometryKind.Block,
                Layers = layers, DepthMm = 80, Level = level, SteadyTolerance = 1e-10,
                Method = layers == 1 ? LinearMethod.Cholesky : LinearMethod.CG
            }
        };
    }

    static Frame Run(Plate p)
    {
        using var s = new PlanarSolver(p);
        for (int i = 0; i < 10000 && !s.Finished; i++) s.Step();
        Assert.True(s.Finished);
        return s.Snapshot();
    }

    static double Read(Frame f, Position point, int layer = 0) =>
        f.Grid!.Probe(point, layer)!(f.Temperature);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OneHotFace(bool cube)
    {
        double Error(MeshLevel level, int layers)
        {
            var p = Square(cube ? layers : 1, level);
            var value = Read(Run(p), p.Probes[0], p.Nz / 2);
            return Math.Abs(value * p.SideCount - 1);
        }
        var coarse = Error(MeshLevel.Coarse, 7);
        var normal = Error(MeshLevel.Normal, 13);
        var fine = Error(MeshLevel.Fine, 25);
        log.WriteLine($"Relative errors {coarse:G6}, {normal:G6}, {fine:G6}, order {Math.Log2(coarse/fine)/2:F3}");
        Assert.True(normal < .01, $"Normal relative error {normal:G6}");
        Assert.InRange(Math.Log2(coarse/fine)/2, 1.7, 2.3);
    }

    [Fact]
    public void Iso10211CaseOne()
    {
        double[,] table = {
            {9.66,13.38,14.73,15.09}, {5.25,8.64,10.32,10.81},
            {3.19,5.61,7.01,7.47}, {2.01,3.64,4.66,5.00},
            {1.26,2.31,2.99,3.22}, {.74,1.36,1.77,1.91}, {.34,.63,.82,.89}
        };
        var f = Run(Square(1, MeshLevel.Fine, 20));
        double max = 0;
        for (int j = 0; j < 7; j++)
            for (int i = 0; i < 4; i++)
                max = Math.Max(max, Math.Abs(Read(f, new(10*(i+1), 10*(j+1))) - table[j,i]));
        log.WriteLine($"Maximum error {max:G6} °C");
        Assert.True(max < .05, $"Maximum error {max:G6} °C");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(13)]
    public void ProductSolution(int layers)
    {
        const double time = 32;
        static double Axis(double x)
        {
            double sum = 0;
            for (int n = 1; n < 32; n += 2)
            {
                double w = n * Math.PI;
                sum += 4 * Math.Sin(w*x) / w * Math.Exp(-12 * time * w*w / 6400);
            }
            return sum;
        }
        var p = Square(layers, MeshLevel.Normal, 0) with { Initial = 1 };
        var f = Run(p with { Options = p.Options with { Dt = .125, FinalTime = time, SteadyTolerance = 0 } });
        foreach (var (x,y,k) in new[] { (.5,.5,layers/2), (.27,.38,layers/3) })
        {
            double exact = Axis(x)*Axis(y)*(layers == 1 ? 1 : Axis((k+.5)/layers));
            double error = Math.Abs(Read(f, new(x*80,y*80), k) - exact);
            log.WriteLine($"Error {error:G6} °C");
            Assert.True(error < .01);
        }
    }

    [Theory]
    [InlineData(Integrator.Implicit, 1)]
    [InlineData(Integrator.BDF2, 2)]
    [InlineData(Integrator.BDF3, 3)]
    public void UniformCooling(Integrator method, int order)
    {
        // A 1 mm sheet with one film of 3750 W/(m² K) decays as exp(-t).
        double Error(int steps)
        {
            var p = Square(1, MeshLevel.Coarse) with { Thickness = 1, Initial = 1, Edges = Enumerable.Repeat(new Edge(),6).ToArray() };
            p.Edges[4] = new(Kind.Convection, 0, 3750);
            var f = Run(p with { Options = p.Options with { Scheme = method, Dt = 1d/steps, FinalTime = 1, SteadyTolerance = 0 } });
            return Math.Abs(f.Temperature.Max() - Math.Exp(-1));
        }
        var observed = Math.Log2(Error(64)/Error(128));
        log.WriteLine($"Time order {observed:F4}");
        Assert.InRange(observed, order-.1, order+.1);
    }

    [Fact]
    public void UniformGenerationAcrossLayers()
    {
        double Error(int n)
        {
            var p = Square(n, MeshLevel.Coarse, 0);
            Array.Fill(p.Edges, new Edge(), 0, 4);
            var f = Run(p with { Sources = [new(45000, false, -1)] });
            return Math.Abs(f.Temperature.Max() - 45000*.08*.08/(8*45));
        }
        double observed = Math.Log(Error(9)/Error(19))/Math.Log(19d/9);
        log.WriteLine($"Space order {observed:F4}");
        Assert.InRange(observed, 1.9, 2.1);
    }

    [Fact]
    public void EccentricCircles()
    {
        var p = Square(1, MeshLevel.Normal) with {
            Width = 40, Height = 40, Outline = new(true,20,20,20,0,Material.Steel),
            Shapes = [new(true,32,20,2,0,Material.Void)], Probes = [new(20,20)]
        };
        p = p.ChangeSides(p.Keys(-1), (_,_) => new(Kind.Temperature,20));
        p = p.ChangeSides(p.Keys(0), (_,_) => new(Kind.Temperature,100));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var study = MeshStudy.Check(p with { Options = p.Options with { Dt = 10, Scheme = Integrator.Implicit } }, timeout.Token);
        var q = study.Single(r => r.Name == "Side(1)");
        double exact = 2*Math.PI*45*80/Math.Acosh((400d+4-144)/80);
        log.WriteLine($"Heat {q}, exact {exact:G8} W");
        Assert.True(Math.Abs(q.Fine-exact)/exact < .006);
        Assert.True(Math.Abs(q.Fine-exact) < Math.Abs(q.Coarse-exact));
        Assert.True(q.Estimate > 0);
    }
}
