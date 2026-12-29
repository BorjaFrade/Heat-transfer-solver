using Shape=HeatEditor.Core.Shape;
using ACadSharp;
using ACadSharp.IO;
using ACadSharp.Entities;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using CSMath;
using HeatEditor.Core;
using Material=HeatEditor.Core.Material;
using static System.Math;

public class CadTests(Xunit.Abstractions.ITestOutputHelper log)
{
    static CadDrawing Drawing(Action<CadDocument> populate,UnitsType unit=UnitsType.Millimeters)
    {
        var doc=new CadDocument();
        doc.Header.InsUnits=unit;
        populate(doc);
        using var buffer=new MemoryStream();
        DxfWriter.Write(buffer,doc,false);
        return CadDrawing.Read(new MemoryStream(buffer.ToArray()));
    }
    static LwPolyline Loop(params (double X,double Y)[] pts) =>
        new(pts.Select(q=>new LwPolyline.Vertex { Location=new(q.X,q.Y) })) { IsClosed=true };

    [Theory]
    [InlineData(UnitsType.Millimeters,1)]
    [InlineData(UnitsType.Inches,25.4)]
    [InlineData(UnitsType.Meters,1000)]
    public void Square(UnitsType unit,double scale)
    {
        var cad=Drawing(d=>{
            double a=100/scale;
            d.Entities.Add(Loop((0,0),(a,0),(a,a),(0,a)));
            d.Entities.Add(new Circle(new XYZ(a/2,a/2,0),a/10));
        },unit);
        var result=cad.Preview(new());
        Assert.NotNull(result.Model);
        Assert.Equal(10000-100*PI,result.Area,6);
        Assert.Equal(Material.Void,result.Model.Shapes[0].Material);
    }

    [Fact]
    public void Bulge()
    {
        var cad=Drawing(d=>{
            var p=Loop((0,0),(20,0));
            foreach(var v in p.Vertices) v.Bulge=1;
            d.Entities.Add(p);
        });
        var r=cad.Preview(new());
        Assert.Equal(100*PI,r.Area,7);
        Assert.Equal(2,r.Model!.Outline!.Sides().Length);
    }

    [Theory]
    [InlineData(.005,true)]
    [InlineData(1,false)]
    public void Gaps(double gap,bool joins)
    {
        var cad=Drawing(d=>{
            var p=Loop((0,0),(20,0),(20,20),(0,20),(0,gap)); p.IsClosed=false;
            d.Entities.Add(p);
            d.Entities.Add(new Line(new XYZ(20,0,0),new XYZ(0,0,0)));
        });
        var r=cad.Preview(new());
        Assert.Equal(joins,r.Model!=null);
        Assert.Contains(r.Warnings,x=>x.Contains("duplicates"));
        if (!joins) Assert.Contains(r.Warnings,x=>x.Contains("gap 1 mm"));
    }

    [Fact]
    public void OrientationAndUnits()
    {
        var cad=Drawing(d=>d.Entities.Add(Loop((0,0),(30,0),(30,5),(5,5),(5,20),(0,20))),UnitsType.Unitless);
        Assert.Throws<InvalidDataException>(()=>cad.Preview(new()));
        var p=cad.Preview(new(Millimeters:1)).Model!;
        Assert.True(p.Solid(new(25,18)));
        Assert.False(p.Solid(new(25,2)));
    }

    [Fact]
    public void NestedInsert()
    {
        var cad=Drawing(d=>{
            var block=new BlockRecord("rectangle");
            d.BlockRecords.Add(block);
            block.Entities.Add(Loop((0,0),(20,0),(20,10),(0,10)));
            var wrapper=new BlockRecord("wrapper");
            d.BlockRecords.Add(wrapper);
            wrapper.Entities.Add(new Insert(block) { XScale=2,YScale=3,Rotation=PI/2 });
            d.Entities.Add(new Insert(wrapper) { InsertPoint=new XYZ(10,25,0) });
        });
        var r=cad.Preview(new());
        Assert.Equal(30,r.Width,6); Assert.Equal(40,r.Height,6); Assert.Equal(1200,r.Area,6);
    }

    [Fact]
    public void Annulus()
    {
        var cad=Drawing(d=>{
            var layer=new Layer("hole"); d.Layers.Add(layer);
            d.Entities.Add(new Circle(new XYZ(0,0,0),20));
            d.Entities.Add(new Circle(new XYZ(0,0,0),10){Layer=layer});
        });
        Edge cold=new(Kind.Convection,20,100),hot=new(Kind.Convection,100,200);
        var p=cad.Preview(new(Layers:new Dictionary<string,CadLayer>{{"0",new(Boundary:cold)},{"hole",new(Boundary:hot)}})).Model!;
        var drawn=p with { Outline=new(true,20,20,20,0,Material.Steel),Shapes=[new(true,20,20,10,0,Material.Void)] };
        drawn=drawn.ChangeSides(drawn.Keys(-1),(_,_)=>cold).ChangeSides(drawn.Keys(0),(_,_)=>hot);
        double q=Equilibrium.Solve(CaseFile.Read(CaseFile.Write(p))).Balance["Side(1)"];
        var f=Equilibrium.Solve(p); log.WriteLine($"Minimum angle {f.Grid!.Angle}, minimum size {f.Grid.Min}, balance {f.Balance.Values.Sum()}");
        log.WriteLine($"Imported {q:G12} W, drawn {Equilibrium.Solve(drawn).Balance["Side(1)"]:G12} W");
        Assert.True(Abs(f.Balance.Values.Sum()) < 1e-6);
        Assert.InRange(q,490,500);
        Assert.True(Abs(q/Equilibrium.Solve(drawn).Balance["Side(1)"]-1)<.002);
    }

    [Fact]
    public void TwoHoles()
    {
        var cad=Drawing(d=>{
            var holes=new Layer("holes"); d.Layers.Add(holes);
            d.Entities.Add(Loop((0,0),(80,0),(80,40),(0,40)));
            foreach(int x in new[]{20,60}) d.Entities.Add(new Circle(new XYZ(x,20,0),5){Layer=holes});
        });
        var p=cad.Preview(new(Layers:new Dictionary<string,CadLayer>{{"0",new(Boundary:new(Kind.Temperature,70))}})).Model!;
        p=p.Include(MaterialLibrary.Defaults.Single(m=>m.Name=="FR-4"),out var material);
        p=p with {Base=material,Outline=p.Outline! with {Material=material}};
        var original=Equilibrium.Solve(p);
        var reopened=CaseFile.Read(CaseFile.Write(p));
        Assert.Equal("FR-4",reopened.Spec(reopened.Base).Name);
        Assert.Equal(70,original.Temperature.Min(),6);
        Assert.Equal(2,reopened.Shapes.Length);
        Assert.Equal(70,Equilibrium.Solve(reopened).Temperature.Min(),6);
    }

    [Fact]
    public void RejectCorruptionAndCrossings()
    {
        Assert.Throws<InvalidDataException>(()=>CadDrawing.Read(new MemoryStream("broken"u8.ToArray())));
        Assert.Null(Drawing(d=>d.Entities.Add(Loop((0,0),(10,10),(0,10),(10,0)))).Preview(new()).Model);
    }

    [Fact]
    public void Depth()
    {
        var p=new Plate(40,40,4,Material.Steel,0,[new Shape(false,0,0,40,40,Material.Copper){FromZ=10,ToZ=20}],
            [new(),new(),new(),new(),new(Kind.Temperature,100),new(Kind.Temperature,0)],[])
            { Options=new(){Geometry=GeometryKind.Block,Layers=4,DepthMm=20} };
        var f=Equilibrium.Solve(CaseFile.Read(CaseFile.Write(p)));
        double q=f.Balance["Face(0)"],expected=100*.04*.04/(.01/45+.01/400);
        log.WriteLine($"Layered wall {q:G14}, expected {expected:G14}");
        Assert.True(Abs(q/expected-1)<1e-6);
        p=p with {Shapes=[new Shape(true,20,20,6,0,Material.Void){ToZ=10}]};
        using var solver=new PlanarSolver(CaseFile.Read(CaseFile.Write(p)),default);
        Assert.Null(solver.Grid.Probe(new(20,20),1));
        Assert.NotNull(solver.Grid.Probe(new(20,20),2));
    }

    [Fact]
    public void OldDrawing()
    {
        var p=CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"examples/bridge.json")));
        var shapes=p.Shapes.Select(s=>s with {ToZ=5}).ToArray();
        Assert.NotEmpty(shapes);
        var saved=CaseFile.Write(p with {Shapes=shapes});
        Assert.Equal(5,CaseFile.Read(saved).Shapes[0].ToZ);
    }

    [Fact]
    public void LargeOutline()
    {
        var cad=Drawing(d=>d.Entities.Add(Loop(Enumerable.Range(0,5000).Select(i=>
            (50*Cos(Tau*i/5000),50*Sin(Tau*i/5000))).ToArray())));
        var clock=System.Diagnostics.Stopwatch.StartNew();
        var p=cad.Preview(new()).Model!;
        log.WriteLine($"Preview {clock.ElapsedMilliseconds} ms");
        Assert.Equal(5000,CaseFile.Read(CaseFile.Write(p)).Outline!.Sides().Length);
        if(Environment.GetEnvironmentVariable("HEATSIM_LARGE")=="1")
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var solver=new PlanarSolver(p,timeout.Token);
            log.WriteLine($"Meshed {solver.Grid.Points.Length} nodes in {clock.ElapsedMilliseconds} ms");
            Assert.True(solver.Grid.Points.Length>=5000);
        }
    }

    [Fact]
    public void EllipticHoleAndReflectedPolyline()
    {
        var p=Drawing(d=>{
            var l=Loop((0,0),(40,0),(40,10),(10,10),(10,30),(0,30));
            l.Normal=new(0,0,-1);
            d.Entities.Add(l);
            d.Entities.Add(new Ellipse {Center=new(-5,15,0),MajorAxisEndPoint=new(3,0,0),RadiusRatio=.5,EndParameter=Tau});
        }).Preview(new(Chord:.001));
        Assert.InRange(Abs(p.Area-(600-4.5*PI)),0,.02);
        Assert.False(p.Model!.Solid(new(5,5)));
        Assert.True(p.Model.Solid(new(35,5)));
        Assert.Single(p.Model.Shapes.Single().Sides().Select(s=>s.Group).Distinct());
    }

    [Fact]
    public void HiddenLayersStartExcluded()
    {
        var cad=Drawing(d=>{
            var off=new Layer("off") {IsOn=false}; var frozen=new Layer("frozen") {Flags=LayerFlags.Frozen};
            d.Layers.Add(off); d.Layers.Add(frozen);
            d.Entities.Add(Loop((0,0),(80,0),(80,40),(0,40)));
            d.Entities.Add(new Circle(new XYZ(20,20,0),5){Layer=off});
            d.Entities.Add(new Circle(new XYZ(60,20,0),5){Layer=frozen});
        });
        Assert.Equal("frozen,off",string.Join(",",cad.Hidden.Order()));
        Assert.Equal(3200,cad.Preview(new()).Area,6);
        // An explicit choice in the import dialog wins.
        var chosen=new Dictionary<string,CadLayer>{{"off",new()}};
        Assert.Equal(3200-25*PI,cad.Preview(new(Layers:chosen)).Area,6);
    }

    [Fact]
    public void OpenLinesCanBeLeftOut()
    {
        var cad=Drawing(d=>{
            d.Entities.Add(Loop((0,0),(80,0),(80,40),(0,40)));
            d.Entities.Add(new Circle(new XYZ(40,20,0),10));
            d.Entities.Add(new Line(new XYZ(-15,20,0),new XYZ(95,20,0)));
            d.Entities.Add(new Line(new XYZ(40,-15,0),new XYZ(40,55,0)));
        });
        Assert.Null(cad.Preview(new()).Model);
        var r=cad.Preview(new(SkipOpen:true));
        Assert.Equal(3200-100*PI,r.Area,6);
        Assert.Equal(80,r.Width,9); Assert.Equal(40,r.Model!.Height,9);
        Assert.Equal(2,r.Removed.Length);
        Assert.Contains(r.Warnings,w=>w.Contains("Leaving out 2 open lines"));

        var broken=Drawing(d=>{
            var p=Loop((0,0),(80,0),(80,40),(0,40),(0,1)); p.IsClosed=false;
            d.Entities.Add(p); d.Entities.Add(new Circle(new XYZ(40,20,0),10));
        }).Preview(new(SkipOpen:true));
        Assert.Null(broken.Model);
        Assert.Contains(broken.Warnings,w=>w.Contains("surrounds the part"));
    }

    static double Meshed(Plate p)
    {
        using var solver=new PlanarSolver(CaseFile.Read(CaseFile.Write(p)),default);
        var q=solver.Grid.Points;
        return solver.Grid.Triangles.Sum(t=>Abs((q[t[1]][0]-q[t[0]][0])*(q[t[2]][1]-q[t[0]][1])
            -(q[t[1]][1]-q[t[0]][1])*(q[t[2]][0]-q[t[0]][0]))/2)*1e6;
    }

    [Theory]
    [InlineData(0,30,.5)]
    [InlineData(100,30,.5)]
    [InlineData(50,0,.5)]
    [InlineData(50,60,.5)]
    [InlineData(100,60,.25)]
    public void HoleOnTheOutlineMakesANotch(double x,double y,double fraction)
    {
        var r=Drawing(d=>{
            d.Entities.Add(Loop((0,0),(100,0),(100,60),(0,60)));
            d.Entities.Add(new Circle(new XYZ(x,y,0),10));
        }).Preview(new());
        Assert.Equal(100,r.Width,9); Assert.Equal(60,r.Height,9);
        Assert.Contains(r.Warnings,w=>w.Contains("crosses the outline"));
        Assert.InRange(Meshed(r.Model!),6000-fraction*100*PI,6000-fraction*100*PI+2.5);
    }

    [Fact]
    public void OverlappingHolesMergeInAnyOrder()
    {
        double union=200*PI-(2*100*Acos(.5)-5*Sqrt(300));
        foreach (var centres in new[]{new[]{40,50},[50,40]})
        {
            var r=Drawing(d=>{
                d.Entities.Add(Loop((0,0),(100,0),(100,60),(0,60)));
                foreach (int x in centres) d.Entities.Add(new Circle(new XYZ(x,30,0),10));
            }).Preview(new());
            Assert.All(r.Model!.Shapes,s=>Assert.Equal(Material.Void,s.Material));
            Assert.InRange(Meshed(r.Model),6000-union,6000-union+4);
        }
    }

    [Fact]
    public void SeparatePartsAndTouchingIslands()
    {
        var parts=Drawing(d=>{
            d.Entities.Add(Loop((0,0),(100,0),(100,60),(0,60)));
            d.Entities.Add(new Circle(new XYZ(130,30,0),10));
        }).Preview(new());
        Assert.Null(parts.Model);
        Assert.Contains(parts.Warnings,w=>w.Contains("2 separate parts"));
        // An island sharing an edge with its hole is still nested in it.
        var island=Drawing(d=>{
            d.Entities.Add(Loop((0,0),(100,0),(100,60),(0,60)));
            d.Entities.Add(Loop((40,20),(60,20),(60,40),(40,40)));
            d.Entities.Add(Loop((40,25),(50,25),(50,35),(40,35)));
        }).Preview(new()).Model!;
        Assert.Equal("Void,Steel",string.Join(",",island.Shapes.Select(s=>s.Material)));
        Assert.Equal(5700,Meshed(island),6);
    }

    [Fact]
    public void SmallCurvesKeepTheirArea()
    {
        // A meshed circle loses 0.64 % of its area at this detail.
        double Removed(Entity hole)=>4800-Drawing(d=>{
            d.Entities.Add(Loop((0,0),(80,0),(80,60),(0,60)));
            d.Entities.Add(hole);
        }).Preview(new()).Area;
        double ellipse=Removed(new Ellipse {Center=new(40,30,0),MajorAxisEndPoint=new(6,8,0),RadiusRatio=.4,EndParameter=Tau});
        Assert.InRange(ellipse/(40*PI),.993,1);
        var spline=new Spline {Degree=2};
        // Rational quadratic circle of radius 5 with weights 1 and √½.
        double q=Sqrt(.5);
        spline.ControlPoints.AddRange([new(45,30,0),new(45,35,0),new(40,35,0),new(35,35,0),new(35,30,0),
            new(35,25,0),new(40,25,0),new(45,25,0),new(45,30,0)]);
        spline.Weights.AddRange([1,q,1,q,1,q,1,q,1]);
        spline.Knots.AddRange([0,0,0,1,1,2,2,3,3,4,4,4]);
        Assert.InRange(Removed(spline)/(25*PI),.993,1);
    }

    [Fact]
    public void Cubic()
    {
        var cad=Drawing(d=>{
            var spline=new Spline {Degree=3};
            spline.ControlPoints.AddRange([new(0,0,0),new(0,10,0),new(10,10,0),new(10,0,0)]);
            spline.Knots.AddRange([0,0,0,0,1,1,1,1]);
            d.Entities.Add(spline);
            d.Entities.Add(new Line(new XYZ(10,0,0),new XYZ(0,0,0)));
        });
        var r=cad.Preview(new(Chord:.001));
        Assert.InRange(Abs(r.Area-60),0,.02);
    }
}
