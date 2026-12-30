using HeatEditor.Core;

public class SimulationTests
{
    static Plate Wall => new(4, 2, 1, Material.Steel, 20, [],
        [new(Kind.Temperature, 100), new(Kind.Temperature, 20), new(), new(), new(), new()],
        [new(.5, .5), new(3.5, .5)]);

    [Theory]
    [InlineData(LinearMethod.CG)]
    [InlineData(LinearMethod.LU)]
    [InlineData(LinearMethod.QR)]
    [InlineData(LinearMethod.Cholesky)]
    public void ImplicitMethodsMatchAnalyticalStep(LinearMethod method)
    {
        foreach (var scheme in new[] { Integrator.Implicit, Integrator.BDF2, Integrator.BDF3 })
        {
            var plate = Wall with { Width = 1, Height = 1, Options = new() { Scheme = scheme, Method = method, Dt = .2, FinalTime = .25, SteadyTolerance = 0 } };
            using var s = new Solver(plate);
            double result = 20;
            foreach (double step in new[] { .2, .05 })
            {
                double be(double t, double h) => t + h * 48 * (60 - t) / (1 + h * 48);
                result = scheme switch
                {
                    Integrator.BDF3 when s.Time == 0 => 2 * be(be(result, step / 2), step / 2) - be(result, step),
                    Integrator.BDF2 when s.Time > 0 => result + (step * 48 * (60 - result) + .05 * (result - 20)) / (1.2 + step * 48),
                    _ => be(result, step)
                };
                s.Step();
                Assert.Equal(result, s.Snapshot().Temperature[0], 8);
            }
            Assert.Equal(.25, s.Time);
            Assert.True(s.Snapshot().AtEnd);
        }
    }

    [Theory]
    [InlineData(GeometryKind.Bar, 4)]
    [InlineData(GeometryKind.Plate, 8)]
    [InlineData(GeometryKind.Block, 24)]
    public void ImplicitMethodsAgreeOnCompositeBlock(GeometryKind geometry, int count)
    {
        double[]? expected = null;
        foreach (var method in Enum.GetValues<LinearMethod>())
        {
            var p = Wall with
            {
                Options = new() { Geometry = geometry, Layers = 3, Scheme = Integrator.Implicit, Method = method, Dt = .02 },
                Shapes = [new(false, 2, 0, 2, 2, Material.Copper)],
                Points = [new(new(.5, .5, .5), 80)]
            };
            p.Edges[5] = new(Kind.Convection, 80, 500);
            using var s = new Solver(p);
            for (int i = 0; i < 5; i++) s.Step();
            var t = s.Snapshot().Temperature;
            Assert.Equal(count, t.Length);
            Assert.Equal(80, t[0]);
            if (geometry == GeometryKind.Block) Assert.NotEqual(t[1], t[17]);
            expected ??= t;
            for (int j = 0; j < t.Length; j++) Assert.InRange(Math.Abs(t[j] - expected[j]), 0, 1e-6);
        }
    }

    [Theory]
    [InlineData(GeometryKind.Bar)]
    [InlineData(GeometryKind.Cylinder)]
    [InlineData(GeometryKind.Sphere)]
    public void SteadyShellFluxMatchesResistance(GeometryKind geometry)
    {
        var p = Wall with { Cell = .1, Options = new() { Geometry = geometry, InnerRadius = 5, Scheme = Integrator.Implicit, Dt = 1, Method = LinearMethod.LU } };
        using var s = new Solver(p);
        for (int i = 0; i < 20; i++) s.Step();
        double flux = geometry switch
        {
            GeometryKind.Bar => 45 * 80 / .004,
            GeometryKind.Cylinder => 2 * Math.PI * 45 * 80 / Math.Log(.009 / .005),
            _ => 4 * Math.PI * 45 * 80 / (1 / .005 - 1 / .009)
        };
        var f = s.Snapshot();
        Assert.Equal(40, f.Temperature.Length);
        Assert.InRange(Math.Abs(f.Flux[0] / flux - 1), 0, .0001);
        Assert.InRange(Math.Abs(f.Flux[0] + f.Flux[1]), 0, .001);
    }
    [Fact]
    public void StepCapAndEndTime()
    {
        using var automatic = new Solver(Wall with { Options = new() { Scheme = Integrator.Explicit } });
        using var s = new Solver(Wall with { Options = new() { Scheme = Integrator.Explicit, Dt = 1, FinalTime = .123, SteadyTolerance = 0 } });
        Assert.Equal(automatic.StepSize, s.StepSize);
        for (int i = 0; i < 100 && !s.Finished; i++) s.Step();
        Assert.Equal(.123, s.Time);
    }
    [Fact]
    public void ThreeDimensionalRoundTrip()
    {
        var plate = Wall with
        {
            Options = new() { Geometry = GeometryKind.Block, Layers = 4, Method = LinearMethod.LU, Dt = .2, FinalTime = 2, Grid = true },
            Probes = [new(1, 1, 2.5)],
            ProbeNames = ["Core"],
            ProbeColors = ["#673399"]
        };
        var saved = CaseFile.Read(CaseFile.Write(plate));
        Assert.Equal(plate.Options, saved.Options);
        Assert.Equal(plate.Probes, saved.Probes);
        Assert.Equal(plate.ProbeNames, saved.ProbeNames);
        Assert.Equal(plate.ProbeColors, saved.ProbeColors);
    }
    [Fact]
    public void MovingProbeAfterDecimationSamplesTheNewCellThroughTheLastFrame()
    {
        var history = new FieldHistory();
        for (int i = 1; i <= 5000; i++) history.Add(i, [i, -i]);
        var trace = new List<(double Time, double Value)>();
        history.Sample(1, trace);
        Assert.InRange(trace.Count, 2, 2049);
        Assert.Equal(1d, trace[0].Time);
        Assert.Equal(5000d, trace[^1].Time);
        Assert.All(trace, s => Assert.Equal(-s.Time, s.Value));
    }
    [Fact]
    public void PastInstantsAreExactOrInterpolated()
    {
        static Frame At(double t) => new(t, 1, [t * 10, -t], new double[6], false, false, .1) { Balance = new() { ["Stored"] = t } };
        var history = new FieldHistory();
        Assert.Null(history.At(1, true));
        history.Add(At(0));
        foreach (double t in new[] { 1d, 2, 4, 8 }) history.Add(At(t));
        Assert.Equal(0d, history.At(-1, false)!.Time);
        Assert.Equal(8d, history.At(99, false)!.Time);
        Assert.Equal(new double[] { 30, -3 }, history.At(3, false)!.Temperature);
        Assert.Equal(5d, history.At(.5, false)!.Temperature[0]);
        // Exact instants keep the balance that was calculated with them.
        var near = history.At(3.1, true)!;
        Assert.Equal((4d, 4d, 40d), (near.Time, near.Balance["Stored"], near.Temperature[0]));
        Assert.Equal(2d, history.At(2.9, true)!.Time);
        // The initial field is not an exported frame, as before.
        Assert.Equal(new double[] { 1, 2, 4, 8 }, history.Frames(At(8)).Select(f => f.Time));
        for (int i = 9; i <= 9000; i++) history.Add(At(i));
        foreach (double t in new[] { .25, 700.4, 8999.5, 9000 }) Assert.Equal(10 * t, history.At(t, false)!.Temperature[0], 6);
        history.Clear();
        Assert.Null(history.At(1, false));
    }
    [Fact]
    public void LargeQrIsRejectedBeforeAllocation()
    {
        var p = Wall with { Width = 46, Height = 46, Options = new() { Geometry = GeometryKind.Block, Layers = 46, Scheme = Integrator.BDF2, Method = LinearMethod.QR } };
        Assert.Equal("settings.memory", Assert.Throws<InvalidDataException>(() => new Solver(p)).Message);
    }
    [Fact]
    public void SparseQrSupportsMoreThanFourHundredCells()
    {
        var p = Wall with { Width = 25, Height = 20, Options = new() { Scheme = Integrator.Implicit, Method = LinearMethod.QR, Dt = .05 } };
        using var s = new Solver(p);
        s.Step();
        Assert.True(s.Snapshot().Temperature[0] > 20);
    }
}
