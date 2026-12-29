using System.Text.Json.Nodes;
using HeatEditor.Core;

public class MigrationTests
{
    // Based on v2 files from 9509211, with unknown names to exercise fallback paths.
    [Theory]
    [InlineData("examples/bridge.json", LinearMethod.Automatic, Integrator.BDF2, 0, false)]
    [InlineData("Fixtures/v2-LU.json", LinearMethod.LU, Integrator.Implicit, .1, false)]
    [InlineData("Fixtures/v2-CG.json", LinearMethod.CG, Integrator.BDF2, 0, false)]
    [InlineData("Fixtures/v2-QR.json", LinearMethod.QR, Integrator.BDF2, .1, true)]
    [InlineData("Fixtures/v2-unknown.json", LinearMethod.Automatic, Integrator.Explicit, .1, false)]
    public void OpenAndSimulate(string path, LinearMethod method, Integrator scheme, double dt, bool warn)
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, path));
        var p = CaseFile.Read(json, out bool replaced);
        Assert.Equal(warn, replaced);
        Assert.Equal(scheme, p.Options.Scheme);
        Assert.Equal(method, p.Options.Method);
        Assert.Equal(dt, p.Options.Dt);
        Assert.Equal(JsonNode.Parse(json)!["domain"]!["cell_mm"]!.GetValue<double>(), p.Cell);
        using var s = new Solver(p);
        s.Step(); Assert.True(s.Time > 0);
        Assert.All(s.Snapshot().Temperature, t => Assert.True(double.IsFinite(t)));
        var saved = CaseFile.Write(p);
        Assert.Equal(4, JsonNode.Parse(saved)!["version"]!.GetValue<int>());
        foreach (var key in new[] { "tolerance", "iterations", "cell_mm", "UnknownSolver", "UnknownScheme", "speed" }) Assert.DoesNotContain(key, saved);
        Assert.Equal(saved, CaseFile.Write(CaseFile.Read(saved, out bool again)));
        Assert.False(again);
    }
    [Theory]
    [InlineData("Cholesky", LinearMethod.Cholesky)]
    [InlineData("CG", LinearMethod.CG)]
    [InlineData("LU", LinearMethod.LU)]
    [InlineData("QR", LinearMethod.QR)]
    [InlineData("Automatic", LinearMethod.Automatic)]
    public void AdaptiveTimeKeepsSelectedSolver(string input, LinearMethod expected)
    {
        var p = CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", "bridge.json")));
        var json = JsonNode.Parse(CaseFile.Write(p))!;
        json["settings"]!["time"]!["linear_solver"] = input;
        var loaded = CaseFile.Read(json.ToJsonString());
        Assert.Equal(0, loaded.Options.Dt);
        Assert.Equal(expected, loaded.Options.Method);
        Assert.Equal(expected.ToString(), JsonNode.Parse(CaseFile.Write(loaded))!["settings"]!["time"]!["linear_solver"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(Integrator.Explicit)]
    [InlineData(Integrator.Implicit)]
    [InlineData(Integrator.BDF2)]
    [InlineData(Integrator.BDF3)]
    public void AutomaticTimePreservesIntegrator(Integrator scheme)
    {
        var p = CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", "bridge.json")));
        var options = p.Options with { Scheme = scheme, Dt = 0, Method = LinearMethod.LU };
        var loaded = CaseFile.Read(CaseFile.Write(p with { Options = options }));
        Assert.Equal(options, loaded.Options);
        using var solver = new Solver(loaded);
        solver.Step();
        Assert.True(solver.Time > 0);
    }

    [Fact]
    public void V3PreservesClippedShapesAndPhysicalDepth()
    {
        var original = CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", "hole.json")));
        var p = Mesh.Resize(original, new() { Geometry = GeometryKind.Block, Accuracy = Accuracy.High }, 30, 50, 5.3, 1.7, 30);
        var q = CaseFile.Read(CaseFile.Write(p));
        Assert.Single(q.Shapes); Assert.Equal(p.Shapes, q.Shapes);
        Assert.Equal(5.3, q.Depth); Assert.Equal(p.Options, q.Options);
    }
}
