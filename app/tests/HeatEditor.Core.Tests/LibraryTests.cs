using HeatEditor.Core;
using System.Text.Json.Nodes;

public class LibraryTests
{
    static Plate Wall()=>new(40,20,2,Material.Steel,0,[],
        [new(Kind.Temperature,100),new(Kind.Temperature,0),new(),new(),new(),new()],[]);

    [Fact]
    public void DataAndLegacyValues()
    {
        var items=MaterialLibrary.Defaults;
        Assert.Equal(25,items.Select(m=>m.Name).Distinct().Count());
        Assert.Equal(items.ToArray(),MaterialLibrary.Parse(MaterialLibrary.Export(items)));
        // Table A.1 lists plain carbon steel at 60.5 W/(m·K), AISI 1010 at 63.9.
        var carbon=items.Single(m=>m.Name=="Carbon steel, plain");
        Assert.Equal((60.5,7854d,434d),(carbon.Conductivity,carbon.Density,carbon.SpecificHeat));
        var p=Wall();
        Assert.Equal(new[]{45d,400,205},p.Materials.Select(p.Conductivity));
        Assert.Equal(new[]{3750000d,3450000,2420000},p.Materials.Select(p.Capacity));
        foreach(var spec in items.Take(3)) Assert.Equal(Solver.Capacity((Material)Array.IndexOf(items.ToArray(),spec)),spec.SpecificHeat*spec.Density,6);
        Assert.Throws<InvalidDataException>(()=>MaterialLibrary.Export([items[0] with {Source=""}]));
        Assert.Throws<InvalidDataException>(()=>MaterialLibrary.Export([items[1] with {Color="red"}]));
    }

    [Fact]
    public void PortableCase()
    {
        string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json");
        try
        {
            var data=MaterialLibrary.Load(path);
            var p=Wall().Include(data[8],out var brass).Include(data[22],out var pcb);
            p=p with {Base=brass,Shapes=[Shape.Polygon([new(5,5),new(8,5),new(8,10)],pcb)]};
            var json=CaseFile.Write(p);
            MaterialLibrary.Save(path,[data[8] with {Conductivity=123}]);
            Assert.Equal(123,MaterialLibrary.Load(path).Single().Conductivity);
            var reopened=CaseFile.Read(json);
            Assert.Equal(110,reopened.Conductivity(reopened.Base));
            Assert.Equal(1900*1369,reopened.Capacity(reopened.Shapes[0].Material));
            Assert.Equal(data[22],reopened.Spec(pcb));
            Assert.Equal(json,CaseFile.Write(reopened));
            Assert.Throws<InvalidOperationException>(()=>p.RemoveMaterial(pcb));
            var changed=(p with {Base=Material.Steel}).RemoveMaterial(brass);
            Assert.Equal(data[22],changed.Spec(changed.Shapes[0].Material));
            var root=JsonNode.Parse(json)!;
            root["materials"]!.AsObject().Remove("slot5");
            Assert.Throws<InvalidDataException>(()=>CaseFile.Read(root.ToJsonString()));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void BuiltInDescriptionsCanChange()
    {
        // Cases embed the wording of their time. Only the properties must match.
        var root=JsonNode.Parse(CaseFile.Write(Wall() with {Embedded=true}))!;
        root["materials"]!["steel"]!["source"]="Earlier wording";
        Assert.Equal(45,CaseFile.Read(root.ToJsonString()).Conductivity(Material.Steel));
        root["materials"]!["steel"]!["density"]=7000;
        Assert.Throws<InvalidDataException>(()=>CaseFile.Read(root.ToJsonString()));
    }

    [Fact]
    public void MigrationAndConductance()
    {
        var old=CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"examples/bridge.json")));
        var saved=CaseFile.Write(old with {Embedded=true});
        Assert.Equal(7,JsonNode.Parse(saved)!["version"]!.GetValue<int>());
        var migrated=CaseFile.Read(saved);
        using var a=new Solver(old); using var b=new Solver(migrated);
        a.Step(); b.Step();
        Assert.Equal(a.Snapshot().Temperature,b.Snapshot().Temperature);
        var plate=Wall().Include(MaterialLibrary.Defaults[8],out var brass);
        var wall=plate with {Base=brass,Thickness=10};
        var f=Equilibrium.Solve(CaseFile.Read(CaseFile.Write(wall)));
        Assert.Equal(55,f.Balance.Values.Max(),6);
        var bar=wall with {Options=new(){Geometry=GeometryKind.Bar,Scheme=Integrator.Explicit}};
        using var run=new Solver(bar);
        Assert.Equal(.9*8530*380*.002*.002/(3*110),run.StepSize,10);
    }
}
