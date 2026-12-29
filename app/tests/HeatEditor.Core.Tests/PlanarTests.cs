using HeatEditor.Core;

public class PlanarTests
{
    static Plate Plate() => new(100, 50, 1, Material.Steel, 20, [new(true, 50, 25, 4, 0, Material.Void)], Enumerable.Repeat(new Edge(), 6).ToArray(), []);
    [Fact]
    public void SplitAndMoveKeepSideConditions()
    {
        var p = Plate();
        var key = new SideKey(0, 0, 0);
        var q = p.ChangeSides([key], (_, _) => new(Kind.Convection, 50, 100, -8, true)).Split(key);
        q = q.ChangeRegion(0, q.Region(0) with { X = 40 });
        Assert.Equal(-4, q.Get(key).Heat);
        Assert.Equal(-4, q.Get(key with { Part = 1 }).Heat);
        Assert.Equal(0, p.Get(key).Heat);
        var all = q.ChangeSides(q.Keys(0), (_, e) => e with { Type = Kind.Temperature });
        Assert.All(all.Keys(0), k => Assert.Equal(0, all.Get(k).Heat));
    }
}
