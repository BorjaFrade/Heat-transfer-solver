using HeatEditor.Core;

public class CustomTests
{
    static Plate Case() => new Plate(2, 1, 1, Material.Custom, 20,
        [new Shape(false, 1, 0, 1, 1, Material.Steel)],
        [new(Kind.Temperature, 100), new(), new(), new()], [new(0, 0), new(1, 0)])
    { Custom = new("Brass", 110, 8500, 380) };

    [Fact]
    public void CustomCellUsesSpecifiedConductivityAndThermalMass()
    {
        var solver = new Solver(Case() with { Options = new() { Scheme = Integrator.Explicit } });
        double g = 2.0 * 110 * 45 / (110 + 45);
        double mass = 8500 * 380 * 1e-6;
        Assert.Equal(0.9 * mass / (220 + g), solver.StepSize, 12);
        solver.Step();
        Assert.Equal(20 + solver.StepSize * 220 * 80 / mass, solver.Snapshot().Temperature[0], 10);
        solver.Step();
        Assert.True(solver.Snapshot().Temperature[1] > 20);
    }

    [Fact]
    public void RoundTripCustomLayer()
    {
        var p = Case();
        p.Shapes[0] = p.Shapes[0] with { Material = Material.Custom };
        var restored = CaseFile.Read(CaseFile.Write(p));
        Assert.Equal(p.Custom, restored.Custom);
        Assert.Equal(Material.Custom, restored.Base);
        Assert.Equal(Material.Custom, restored.Shapes[0].Material);
    }

    [Theory]
    [InlineData("conductivity")]
    [InlineData("density")]
    [InlineData("specific_heat")]
    [InlineData("name")]
    public void InvalidProperty(string field)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(CaseFile.Write(Case()))!;
        root["custom_material"]![field] = 0;
        Assert.Contains("custom_material." + field,
            Assert.Throws<InvalidDataException>(() => CaseFile.Read(root.ToJsonString())).Message);
    }

    [Fact]
    public void MissingDefinition()
    {
        Assert.Throws<InvalidDataException>(() => CaseFile.Read(CaseFile.Write(Case() with { Custom = null })));
    }
}
