using HeatEditor.Core;
using static System.Math;

public class RadialTests
{
    static Shape Ring(double r,Material m,Edge e)=>new(true,30,30,r,0,m){Path=[new(0,new(r,0),360,[new(0,e)])]};
    static readonly Edge Hot=new(Kind.Convection,100,200),Cold=new(Kind.Convection,20,50);
    static Plate Tube()=>new(60,60,5,Material.Steel,20,[Ring(10,Material.Void,Hot)],
        Enumerable.Repeat(new Edge(),6).ToArray(),[new(45,30)]) {Outline=Ring(30,Material.Steel,Cold)};
    [Fact]
    public void AnythingWithoutSymmetryUsesTriangles()
    {
        bool Radial(Plate p) { using var s=ThermalSolver.Create(p); return s is RadialSolver; }
        var p=Tube();
        Assert.True(Radial(p));
        Assert.True(Radial(p.Split(p.Keys(-1).Single())));
        Assert.False(Radial(p with {Shapes=[p.Shapes[0] with {X=31}]}));
        Assert.False(Radial(p with {Shapes=[..p.Shapes,new Shape(false,45,28,4,4,Material.Copper)]}));
        Assert.False(Radial(p with {Points=[new(new(45,30),50)]}));
        Assert.False(Radial(p with {Sources=[new(5,A:new(45,30))]}));
        Assert.False(Radial(p with {Edges=[..p.Edges.Take(5),Cold]}));
        Assert.False(Radial(p with {Outline=null}));
        var split=p.Split(p.Keys(-1).Single());
        Assert.False(Radial(split.ChangeSides([split.Keys(-1).First()],(_,_)=>Hot)));
        var sphere=p with {Options=p.Options with {Geometry=GeometryKind.Sphere}};
        Assert.True(Radial(sphere));
        Assert.Contains("concentric",Assert.Throws<InvalidDataException>(()=>Radial(sphere with {Shapes=[p.Shapes[0] with {X=31}]})).Message);
    }

    [Fact]
    public void BothMethodsAgree()
    {
        // Layers, a heated zone and applied heat, also in an extruded block.
        var p=Tube() with {Thickness=250};
        p=p with {Shapes=[Ring(22,Material.Copper,new()),Ring(10,Material.Void,new(Heat:40,Total:true))],Sources=[new(2e5,false,0),new(3,true,-1)],
            Options=p.Options with {Level=MeshLevel.Fine}};
        foreach(var q in new[]{p,p with {Options=p.Options with {Geometry=GeometryKind.Block,DepthMm=250,Layers=2}}})
        {
            var f=Equilibrium.Solve(q);
            using var planar=new PlanarSolver(q with {Options=q.Options with {SteadyTolerance=1e-7}});
            while(!planar.Finished) planar.Step();
            var g=planar.Snapshot();
            Assert.Equal(g.Temperature.Length,f.Temperature.Length);
            Assert.Equal(g.Balance.Keys.Order(),f.Balance.Keys.Order());
            foreach(var key in f.Balance.Keys.Where(k=>k!="Stored")) Assert.InRange(f.Balance[key]/g.Balance[key],.99,1.01);
            Assert.InRange(f.Temperature.Zip(g.Temperature,(a,b)=>Abs(a-b)).Max(),0,.6);
        }
    }

    [Theory]
    [InlineData(GeometryKind.Cylinder)]
    [InlineData(GeometryKind.Sphere)]
    public void OlderRadialCasesBecomeRoundParts(GeometryKind kind)
    {
        var strip=new Plate(20,10,.1,Material.Steel,20,[new Shape(false,12,0,8,10,Material.Copper)],
            [Hot,Cold,new(),new(),new(),new()],[new(5,5)]) {Options=new(){Geometry=kind,InnerRadius=10},Sources=[new(1e5,false,0),new(2,true,0),new(3e4,false,-1)]};
        var p=CaseFile.Read(CaseFile.Write(strip));
        Assert.Equal(kind==GeometryKind.Sphere?GeometryKind.Sphere:GeometryKind.Plate,p.Options.Geometry);
        Assert.Equal((60d,30d),(p.Width,p.Outline!.W));
        Assert.Equal(new Position(45,30),p.Probes[0]);
        Assert.Equal(Material.Copper,p.Base);
        Assert.Equal(CaseFile.Write(p),CaseFile.Write(CaseFile.Read(CaseFile.Write(p))));
        var old=Equilibrium.Solve(strip); var f=Equilibrium.Solve(p);
        double[] rates=[f.Balance["Side(2)"],f.Balance["Side(0)"]];
        for(int i=0;i<2;i++) Assert.InRange(rates[i]/old.Flux[i],.9999,1.0001);
        // A fixed cell has no equivalent circle, so the strip is kept.
        var pinned=CaseFile.Read(CaseFile.Write(strip with {Points=[new(new(5.05,5),50)]}));
        Assert.True(pinned.Radial);
    }

    [Fact]
    public void SphereFromDiameters()
    {
        var p=Tube().AsSphere(80,40);
        Assert.Equal((80d,40d,20d),(p.Width,p.Outline!.W,p.Shapes.Single().W));
        Assert.Equal(Hot,p.Get(p.Keys(0).Single())); Assert.Equal(Cold,p.Get(p.Keys(-1).Single()));
        Assert.Empty(p.AsSphere(80,0).Shapes);
        var fresh=new Plate(100,50,1,Material.Copper,20,[],Enumerable.Repeat(new Edge(),6).ToArray(),[]).AsSphere(50,20);
        Assert.All(fresh.Probes,q=>Assert.True(fresh.Solid(q)));
        var f=Equilibrium.Solve(p);
        Assert.Equal(4*PI*.04*.04,f.Grid!.Area(p.Keys(-1).Single(),p),12);
        double exact=80/(1/(200*4*PI*.0004)+(1/.02-1/.04)/(4*PI*45)+1/(50*4*PI*.0016));
        Assert.InRange(f.Balance["Side(1)"]/exact,.99999,1.00001);
    }
}
