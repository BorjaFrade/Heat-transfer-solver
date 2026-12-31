using HeatEditor.Core;

public class FixedPointTests
{
    static Plate Bar() => new Plate(3, 1, 1, Material.Steel, 20, [],
        [new(), new(), new(), new()], [new(0, 0), new(3, 0)])
    {
        Points = [new(new(1.5, .5), 80)]
    };

    [Fact]
    public void FixedCellHeatsBothNeighborsWithoutExternalFlux()
    {
        var solver = new Solver(Bar() with { Options = new() { Scheme = Integrator.Explicit, Dt = 1000 } });
        Assert.Equal(80, solver.Snapshot().Temperature[1]);
        solver.Step();
        var frame = solver.Snapshot();
        Assert.Equal(74, frame.Temperature[0], 10);
        Assert.Equal(74, frame.Temperature[2], 10);
        for (int i = 0; i < 50; i++) solver.Step();
        Assert.All(solver.Snapshot().Temperature, t => Assert.Equal(80, t, 8));
        Assert.All(solver.Snapshot().Flux, q => Assert.Equal(0, q));
    }

    [Fact]
    public void TwoPrescribedCellsGiveLinearSteadyState()
    {
        var p = Bar() with { Points = [new(new(.5, .5), 100), new(new(2.5, .5), 20)] };
        var s = new Solver(CaseFile.Read(CaseFile.Write(p)));
        for (int i = 0; i < 50; i++) s.Step();
        Assert.Equal(60, s.Snapshot().Temperature[1], 8);
        Assert.True(s.Snapshot().Steady);
    }

    [Fact]
    public void VoidDisablesPoint()
    {
        var s = new Solver(Bar() with { Shapes = [new(false, 1, 0, 1, 1, Material.Void)] });
        s.Step();
        Assert.All(s.Snapshot().Temperature, t => Assert.Equal(20, t));
    }

    [Fact]
    public void DuplicateCellsAreRejected()
    {
        var p = Bar() with { Points = [new(new(1.1, .2), 90), new(new(1.8, .8), 70)] };
        Assert.Throws<InvalidDataException>(() => CaseFile.Read(CaseFile.Write(p)));
    }
}
