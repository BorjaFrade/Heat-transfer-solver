using HeatEditor.Core;
using System.Text;
using System.Text.Json.Nodes;

public class SolidTests(Xunit.Abstractions.ITestOutputHelper log)
{
    static string Box(int a,int b)=>$"""
        o block{a}
        v {a} 0 0
        v {b} 0 0
        v {b} 20 0
        v {a} 20 0
        v {a} 0 20
        v {b} 0 20
        v {b} 20 20
        v {a} 20 20
        f -5 -6 -7 -8
        f -4 -3 -2 -1
        f -8 -7 -3 -4
        f -7 -6 -2 -3
        f -6 -5 -1 -2
        f -5 -8 -4 -1
        """+"\n";
    static Plate Wall(bool pair)
    {
        var p=SolidImport.Create(Encoding.UTF8.GetBytes(pair?Box(0,10)+Box(10,20):Box(0,20)),new(true,1),1);
        var s=p.Imported!;
        foreach(var f in s.Grid.Faces)
        {
            if(f[1]==0)s.File.Boundaries[(int)f[2]]=new(Kind.Temperature,100);
            if(f[1]==1)s.File.Boundaries[(int)f[2]]=new(Kind.Temperature,0);
        }
        if(pair)s.File.Bodies[1]=Material.Copper;
        return p;
    }
    [Fact]
    public void VariableSourcesAreRejectedInsteadOfIgnored()
    {
        var p=Wall(false) with {Sources=[new(5,A:new(10,10,10))]};
        Assert.Equal(5,CaseFile.Read(CaseFile.Write(p)).Sources[0].Power);
        p=p with {Sources=[p.Sources[0] with {Variation=new(VariationKind.Sine) {Period=10}}]};
        var error=Assert.Throws<InvalidDataException>(()=>CaseFile.Read(CaseFile.Write(p)));
        Assert.Contains("constant heat sources",error.Message);
    }
    [Fact]
    public void GenerationHeatsABodyWithoutAWarning()
    {
        var p=Wall(false);
        var solid=p.Imported!;
        p=p with {Imported=solid with {File=solid.File with {WattsPerM3=[1e8]}}};
        var frame=Equilibrium.Solve(p);
        Assert.True(frame.Temperature.Max()>100);
        Assert.False(frame.OutsideRange);
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Conductance(bool pair)
    {
        var p=Wall(pair);
        var json=CaseFile.Write(p);
        var reopened=CaseFile.Read(json);
        Assert.Equal(json,CaseFile.Write(reopened));
        var frame=Equilibrium.Solve(reopened);
        double expected=100*.02*.02/(.01/45+.01/(pair?400:45));
        log.WriteLine($"Q {frame.Balance.Values.Max():G13}, expected {expected:G13}, net {frame.Balance.Values.Sum():G8}");
        Assert.True(Math.Abs(frame.Balance.Values.Sum())<1e-6);
        Assert.Equal(expected,frame.Balance.Values.Max(),5);
        if(pair)return;
        var block=new Plate(20,20,1,Material.Steel,20,[],[new(Kind.Temperature,100),new(Kind.Temperature,0),new(),new(),new(),new()],[])
            {Options=new(){Geometry=GeometryKind.Block,Layers=20,DepthMm=20}};
        var reference=Equilibrium.Solve(block);
        double error=Enumerable.Range(0,20).Max(i=>Math.Abs(Export.Probe(block,reference,new(i+.5,10,10))-Export.Probe(p,frame,new(i+1.5,11,11))));
        log.WriteLine($"Cube maximum difference {error:G8} C");
        Assert.True(error<.1);
        var node=JsonNode.Parse(json)!;
        node["solid"]!["sha256"]="invalid";
        Assert.Throws<InvalidDataException>(()=>CaseFile.Read(node.ToJsonString()));
    }

    [Fact]
    public void LegacyAndCancellation()
    {
        var old=CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"examples/bridge.json")));
        Assert.Null(CaseFile.Read(CaseFile.Write(old)).Imported);
        var data=Encoding.UTF8.GetBytes(Box(0,20));
        Assert.Throws<OperationCanceledException>(()=>SolidImport.Create(data,new(true,1),1,new(true)));
        using var cts=new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(()=>SolidImport.Create(data,new(true,1),1,cts.Token,x=>{if(x>=20)cts.Cancel();}));
        var open=Encoding.UTF8.GetBytes(Box(0,20).Replace("f -5 -8 -4 -1",""));
        Assert.Equal(4,SolidImport.Inspect(open,new(true,1)).Open);
        Assert.Throws<InvalidDataException>(()=>SolidImport.Create(open,new(true,1),1));
        Assert.True(SolidImport.Create(open,new(true,1,BestEffort:true),1).Imported!.Grid.Differences>0);
    }

    [Theory]
    [InlineData(Integrator.Explicit)]
    [InlineData(Integrator.Implicit)]
    [InlineData(Integrator.BDF2)]
    [InlineData(Integrator.BDF3)]
    public void Storage(Integrator scheme)
    {
        var p=Wall(false);
        p.Imported!.File.WattsPerM3[0]=1e5;
        p=p with {Options=p.Options with {Scheme=scheme}, Sources=[new(2,A:new(11,11,11))]};
        using var run=new Solver(p);
        for(int i=0;i<5;i++)
        {
            run.Step();
            var b=run.Snapshot().Balance;
            Assert.Equal(2.8,b["Generation"],8);
            Assert.True(Math.Abs(b.Values.Sum()-2*b["Stored"])<1e-5);
        }
    }

    [Fact]
    public void HexahedraExcludeVoid()
    {
        var p=Wall(true);
        var path=Path.GetTempFileName();
        try
        {
            Export.Vtu(path,p,Equilibrium.Solve(p));
            var piece=System.Xml.Linq.XDocument.Load(path).Descendants("Piece").Single();
            Assert.Equal("8000",piece.Attribute("NumberOfCells")!.Value);
            string[] Values(string key)=>piece.Descendants("DataArray").Single(a=>a.Attribute("Name")?.Value==key).Value
                .Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(64000,Values("connectivity").Length);
            Assert.Equal(8000,Values("Temperature_C").Length);
            Assert.Equal(4000,Values("Body").Count(b=>b=="2"));
            Assert.All(Values("types"),t=>Assert.Equal("12",t));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ProjectedContactAndRadiation()
    {
        var p=Wall(true) with{Physics=new([],Contacts:[new(0,1,.002)])};
        var f=Equilibrium.Solve(CaseFile.Read(CaseFile.Write(p)));
        Assert.Equal(100*.02*.02/(.01/45+.01/400+.002),f.Balance.Values.Max(),5);
        var s=p.Imported!;
        int zone=Array.FindIndex(s.File.Boundaries,e=>e.Type==Kind.Temperature&&e.Value==0);
        s.File.Boundaries[zone]=new();
        var profile=new Variation(VariationKind.Table){Points=[[0,0],[1,1e6]]};
        var physics=p.Physics! with{Boundaries=[new(zone,Emissivity:.8,Environment:0)],Generation=new(){[0]=profile},Instant=1};
        var hot=Equilibrium.Solve(p with{Physics=physics});
        Assert.True(hot.Balance.Values.Min()<0);
        Assert.True(Math.Abs(hot.Balance.Values.Sum())<1e-6);
    }
}
