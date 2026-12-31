using HeatEditor.Core;

// A body with one node has a long time constant, so its first automatic step
// is long too. It must meet the accuracy preset like the others.
public class AutomaticStepTests(Xunit.Abstractions.ITestOutputHelper log)
{
    [Theory]
    [InlineData(Integrator.Explicit, 3.5)]
    [InlineData(Integrator.Implicit, 3.5)]
    [InlineData(Integrator.BDF2, .5)]
    [InlineData(Integrator.BDF3, .25)]
    public void SmallBodyCools(Integrator method, double limit)
    {
        foreach (var physics in new[] { null, new ThermalPhysics([]) })
        {
            var p = new Plate(1, 10, 1, Material.Custom, 1000, [], [new(Kind.Convection, 20, 50), new(), new(), new(), new(), new()], [])
            {
                Custom = new("Lumped", 1e6, 10000, 2000),
                Physics = physics,
                Options = new() { Geometry = GeometryKind.Bar, FinalTime = 600, SteadyTolerance = 0, Scheme = method }
            };
            using var s = ThermalSolver.Create(p);
            double worst = 0;
            int steps = 0;
            for (; !s.Finished; steps++)
            {
                s.Step();
                worst = Math.Max(worst, Math.Abs(s.Snapshot().Temperature[0] - 20 - 980 * Math.Exp(-s.Time / 400)));
            }
            log.WriteLine($"{method}, {steps} steps, largest error {worst:F4} K");
            Assert.True(worst < limit);
        }
    }
}
