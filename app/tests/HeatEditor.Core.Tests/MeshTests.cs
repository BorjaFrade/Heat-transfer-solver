using HeatEditor.Core;

public class MeshTests
{
    static Plate Source => new Plate(100, 50, 1, Material.Steel, 20,
        [new(false, 70, 0, 10, 5, Material.Void), new(false, 45, 20, 20, 4, Material.Copper), new(true, 51, 10, 2, 0, Material.Void)],
        [new(), new(), new(), new(), new(), new()], [new(49, 4), new(60, 4)])
    {
        Points = [new(new(49, 10), 80), new(new(60, 10), 40)]
    };

    [Fact]
    public void ClosestSpacingPreservesSize()
    {
        var p = Mesh.Resize(Source, new(), 100, 50, 0, .3, 20);
        Assert.Equal(333, p.Nx); Assert.Equal(167, p.Ny);
        Assert.Equal(100.0 / 333, p.Dx); Assert.Equal(50.0 / 167, p.Dy);
        Assert.Contains("0.3003", p.SpacingText);
        Assert.Equal(p.Count - 1, p.Index(new(100, 50)));
    }
    [Fact]
    public void ResizeKeepsPartialShapesAndOneUndoRestoresEverything()
    {
        var original = Source; var history = new History(original);
        var next = Mesh.Resize(original, new(), 50, 50, 0, 1, 20);
        Assert.Equal(2, next.Shapes.Length);
        Assert.True(next.Shapes[1].Contains(49.5, 10));
        Assert.Single(next.Points); Assert.Single(next.Probes);
        Assert.Equal("A", Assert.Single(next.ProbeNames));
        history.Commit(next); history.Move(false);
        Assert.Same(original, history.Current); Assert.False(history.CanUndo);
    }
    [Fact]
    public void BlockSpacingUsesActualThicknessForFlux()
    {
        var p = Mesh.Resize(Source with { Shapes = [], Points = [] }, new() { Geometry = GeometryKind.Block }, 100, 50, 4.4, 2, 20);
        p.Edges[5] = new(Kind.Temperature, 100);
        using var s = new Solver(p);
        Assert.Equal(2, p.Nz);
        Assert.Equal(45 * .1 * .05 * 80 / .0011, s.Snapshot().Flux[5], 6);
    }
}
