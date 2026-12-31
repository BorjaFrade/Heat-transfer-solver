using System.Text.RegularExpressions;
using HeatEditor.Core;

public class PhysicsEditingTests
{
    static readonly Variation Ramp = new(VariationKind.Table) { Points = [[0, 20], [10, 90]] };
    static Plate Part() => new(100, 40, 5, Material.Steel, 20, [new(false, 10, 10, 10, 10, Material.Copper), new(true, 60, 20, 8, 0, Material.Void)],
        [new(Kind.Convection, 20, 10), new(), new(), new(), new(Kind.Convection, 25, 10), new()], [])
    { Points = [new(new(30, 5), 50), new(new(80, 5), 70)] };
    // Sides of the part are 0 to 3, the copper square 4 to 7, the hole 8 and the faces 9 and 10.
    static Plate WithLaws(Plate p) => p with
    {
        Physics = new([new(3, Emissivity: .3), new(5, Flux: Ramp), new(8, Emissivity: .8), new(9, Emissivity: .9)], Fixed: new() { [1] = Ramp })
    };
    static double[] Emissivities(Plate p) => p.Physics!.Boundaries.OrderBy(b => b.Index).Select(b => b.Emissivity).ToArray();
    static Plate Commit(Plate old, Plate next) { var h = new History(old); h.Commit(next); return h.Current; }

    [Fact]
    public void ConditionsStayOnTheirSurfaces()
    {
        var p = WithLaws(Part());
        p.Physics!.Validate(p);
        var added = Commit(p, p with { Shapes = [.. p.Shapes, new(false, 80, 20, 5, 5, Material.Copper)] });
        Assert.Equal(new[] { 3, 5, 8, 13 }, added.Physics!.Boundaries.Select(b => b.Index).Order().ToArray());
        var removed = Commit(p, p with { Shapes = [p.Shapes[1]] });
        Assert.Equal(new[] { 3, 4, 5 }, removed.Physics!.Boundaries.Select(b => b.Index).Order().ToArray());
        Assert.Equal(new[] { .3, .8, .9 }, Emissivities(removed));
        var swapped = Commit(p, p with { Shapes = [p.Shapes[1], p.Shapes[0]] });
        Assert.Equal(new[] { .3, .8, 0, .9 }, Emissivities(swapped));
        var moved = Commit(p, p with { Shapes = [p.Shapes[0] with { X = 12 }, p.Shapes[1]] });
        Assert.Same(p.Physics, moved.Physics);
        foreach (var next in new[] { added, removed, swapped }) next.Physics!.Validate(next);
    }

    [Fact]
    public void SplittingASideKeepsItsCondition()
    {
        var p = WithLaws(Part());
        var path = p.Boundary(-1).ToArray();
        path[3] = path[3] with { Parts = [path[3].Parts[0], new(.5, path[3].Parts[0].Condition)] };
        var next = Commit(p, p.ChangeRegion(-1, p.Region(-1) with { Path = path }));
        Assert.Equal(new[] { .3, .3, 0, .8, .9 }, Emissivities(next));
        next.Physics!.Validate(next);
    }

    [Fact]
    public void PointsBarsAndFixedSurfaces()
    {
        var p = WithLaws(Part());
        var fewer = Commit(p, p with { Points = [p.Points[1]] });
        Assert.Same(Ramp, fewer.Physics!.Fixed![0]);
        Assert.Equal(1, fewer.Physics.Fixed.Count);
        // The left side of the rectangle is the left end of the bar.
        var bar = Commit(p, p with { Shapes = [], Points = [], Options = new() { Geometry = GeometryKind.Bar } });
        Assert.Equal(0, Assert.Single(bar.Physics!.Boundaries).Index);
        var plate = Commit(bar, bar with { Options = new() { Geometry = GeometryKind.Plate } });
        Assert.Equal(3, Assert.Single(plate.Physics!.Boundaries).Index);
        // Radiation cannot act on a surface with a prescribed temperature.
        var held = Commit(p, p with { Edges = EdgesWith(p, 4, new(Kind.Temperature, 100)) });
        held.Physics!.Validate(held);
        Assert.Equal(new[] { .3, 0, .8, 0 }, Emissivities(held));
    }
    static Edge[] EdgesWith(Plate p, int i, Edge e) { var edges = p.Edges.ToArray(); edges[i] = e; return edges; }

    [Fact]
    public void RemovingAMaterialMovesItsProperties()
    {
        var p = Part().Include(new("One", 10, 1000, 500, "#112233", 20, "Test"), out var one).Include(new("Two", 20, 1000, 500, "#445566", 20, "Test"), out var two);
        p = p with
        {
            Base = two,
            Physics = new([], Contacts: [new((int)two, 1, .01)], Axes: new() { [(int)two] = [1, 2, 3] }, Properties: new() { [(int)one] = new([[0, 1]]), [(int)two] = new([[0, 5]]) })
        };
        var next = p.RemoveMaterial(one);
        int slot = (int)next.Base;
        Assert.Equal("Two", next.Spec(next.Base).Name);
        Assert.Equal(5, Assert.Single(next.Physics!.Properties!).Value.K![0][1]);
        Assert.True(next.Physics.Properties!.ContainsKey(slot) && next.Physics.Axes!.ContainsKey(slot) && next.Physics.Contacts![0].A == slot);
    }

    // Heat crosses the depth of a block that radiates. The exported field has to
    // carry the same flux in every layer, with k(T), and leave through the face.
    [Fact]
    public void ExportedFluxUsesTheActualConductivity()
    {
        var p = new Plate(20, 20, 10, Material.Custom, 20, [], [new(), new(), new(), new(), new(Kind.Temperature, 800), new()], [])
        {
            Custom = new("Hot", 50, 7850, 450),
            Options = new() { Geometry = GeometryKind.Block, Layers = 8, DepthMm = 100 },
            Physics = new([new(5, Emissivity: .8)], Properties: new() { [(int)Material.Custom] = new([[0, 50], [1000, 25]]) })
        };
        var f = Equilibrium.Solve(p);
        string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".vtu");
        try
        {
            Export.Vtu(file, p, f);
            var text = Regex.Match(File.ReadAllText(file), "Name=\"HeatFlux_W_m2\"[^>]*>(.*?)</DataArray>", RegexOptions.Singleline).Groups[1].Value;
            double expected = f.Balance["Face(0)"] / 4e-4;
            Assert.True(expected > 1000);
            foreach (var row in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                Assert.InRange(double.Parse(row.Split(' ')[2], System.Globalization.CultureInfo.InvariantCulture) / expected, .98, 1.02);
        }
        finally { File.Delete(file); }
    }
}
