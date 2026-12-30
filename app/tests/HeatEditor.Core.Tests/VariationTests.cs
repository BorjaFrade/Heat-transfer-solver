using HeatEditor.Core;
using static System.Math;

public class VariationTests(Xunit.Abstractions.ITestOutputHelper log)
{
    static readonly Variation Pulses=new(VariationKind.Pulses) {Low=2,Period=7,On=1.5,Start=3};
    // Capacity 3.75e6 J/(m³ K) over 40 × 20 × 10 mm gives 30 J/K.
    static Plate Slab(GeometryKind kind,Source source,Integrator scheme=Integrator.BDF2)=>
        new(40,20,4,Material.Steel,0,[new(true,20,10,4,0,Material.Copper)],[new(),new(),new(),new(),new(),new()],[new(10,10,5)])
        {
            Thickness=10,Sources=[source],BarAreaMm2=kind==GeometryKind.Bar?200:null,
            Options=new() {Geometry=kind,Scheme=scheme,FinalTime=20,SteadyTolerance=0,DepthMm=kind==GeometryKind.Block?10:0,Layers=2}
        };
    static Frame Run(Plate p,Action<Frame>? each=null)
    {
        using var s=ThermalSolver.Create(p);
        while(!s.Finished) { s.Step(); if(each!=null) each(s.Snapshot()); }
        return s.Snapshot();
    }

    [Theory]
    [InlineData(GeometryKind.Plate,Integrator.Explicit)]
    [InlineData(GeometryKind.Plate,Integrator.Implicit)]
    [InlineData(GeometryKind.Plate,Integrator.BDF2)]
    [InlineData(GeometryKind.Plate,Integrator.BDF3)]
    [InlineData(GeometryKind.Block,Integrator.BDF2)]
    public void PulsesReleaseTheirEnergyAndTheBalanceCloses(GeometryKind kind,Integrator scheme)
    {
        // Pulses at 3, 10 and 17 s of 1.5 s each over a base of 2 W.
        double joules=2*20+3*1.5*(50-2);
        foreach(var place in new Source[] {new(50,Region:-1),new(50,Region:0),new(50,A:new(10,10)),new(50,A:new(5,5),B:new(35,5))})
        {
            var p=Slab(kind,place with {Variation=Pulses},scheme);
            double stored=0,last=0,worst=0;
            Run(p,f=>
            {
                stored+=f.Balance["Stored"]*(f.Time-last); last=f.Time;
                worst=Max(worst,Abs(f.Balance.Where(b=>b.Key!="Stored").Sum(b=>b.Value)-f.Balance["Stored"]));
            });
            // A step returns its own storage rate, which BDF weights spread over time.
            log.WriteLine($"{kind} {scheme} stored {stored:F4} J of {joules} J, residual {worst:E1} W");
            Assert.InRange(worst,0,1e-6);
            if(scheme is Integrator.Explicit or Integrator.Implicit) Assert.InRange(stored/joules,1-1e-9,1+1e-9);
        }
    }

    [Fact]
    public void BarsAndRoundPartsReceiveTheSameEnergy()
    {
        var bar=Slab(GeometryKind.Bar,new(50,Region:-1) {Variation=Pulses}) with {Shapes=[]};
        double joules=2*20+3*1.5*(50-2);
        // 40 mm × 200 mm² of steel hold 30 J/K.
        Assert.InRange(Run(bar).Temperature.Average()*30/joules,1-1e-6,1+1e-6);
        var disk=new Plate(20,20,2,Material.Steel,0,[],[new(),new(),new(),new(),new(),new()],[new(10,10)])
        {
            Outline=new(true,10,10,10,0,Material.Steel),Thickness=5,Options=new() {FinalTime=20,SteadyTolerance=0},
            Sources=[new(50,Region:-1) {Variation=Pulses}]
        };
        double capacity=3.75e6*PI*1e-4*.005;
        using var s=ThermalSolver.Create(disk);
        Assert.True(s is RadialSolver);
        double highest=0;
        while(!s.Finished) { s.Step(); highest=Max(highest,s.Snapshot().Balance["Region(0)"]); }
        Assert.InRange(s.Snapshot().Temperature.Average()*capacity/joules,1-1e-6,1+1e-6);
        Assert.Equal(50,highest,9);
    }

    [Fact]
    public void ConstantTableEqualsConstantPower()
    {
        foreach(var kind in new[] {GeometryKind.Bar,GeometryKind.Plate,GeometryKind.Block})
        {
            var p=Slab(kind,new(50,Region:-1));
            var table=p with {Sources=[p.Sources[0] with {Variation=new(VariationKind.Table) {Points=[[0,50]]}}]};
            var a=Run(p); var b=Run(table);
            Assert.True(a.Temperature.Zip(b.Temperature).All(t=>Abs(t.First-t.Second)<1e-9));
        }
    }

    [Fact]
    public void PrescribedNodesAbsorbVariableHeat()
    {
        var p=Slab(GeometryKind.Plate,new(50,Region:-1) {Variation=Pulses}) with {Points=[new(new(5,5),0)]};
        double worst=0;
        Run(p,f=>worst=Max(worst,Abs(f.Balance.Where(b=>b.Key!="Stored").Sum(b=>b.Value)-f.Balance["Stored"])));
        Assert.InRange(worst,0,1e-6);
    }

    [Fact]
    public void SteadyStopWaitsForTheLastChange()
    {
        // Nothing happens for 100 s, so the rate alone would stop at once.
        var p=Slab(GeometryKind.Plate,new(0,Region:-1) {Variation=new(VariationKind.Table) {Points=[[0,0],[100,0],[101,30],[102,0]]}});
        p=p with {Options=p.Options with {FinalTime=0,SteadyTolerance=.002}};
        var f=Run(p);
        Assert.True(f.Steady && f.Time>=102);
        Assert.InRange(f.Temperature.Average(),.9,1.1);
        var endless=p with {Sources=[new(5,Region:-1) {Variation=Pulses}]};
        Assert.Equal(Plate.EndlessRule,Assert.Throws<InvalidDataException>(()=>Run(endless)).Message);
    }

    [Fact]
    public void DirectSteadyStateUsesTheMeanOrTheFinalPower()
    {
        var p=Slab(GeometryKind.Plate,new(50,Region:-1));
        p=p with {Edges=[new(Kind.Convection,20,100),new(),new(),new(),new(),new()],Options=p.Options with {FinalTime=0,SteadyTolerance=.002}};
        double Mean(double power,Variation? v=null)=>Equilibrium.Solve(p with {Sources=[p.Sources[0] with {Power=power,Variation=v}]}).Temperature.Average();
        Assert.Equal(Mean(2+48*1.5/7),Mean(50,Pulses),8);
        Assert.Equal(Mean(26),Mean(50,new(VariationKind.Sine) {Low=2,Period=9}),8);
        Assert.Equal(Mean(2),Mean(50,new(VariationKind.Decay) {Low=2,Period=9}),8);
        Assert.Equal(Mean(7),Mean(50,new(VariationKind.Table) {Points=[[0,1],[5,7]]}),8);
        Assert.Equal(Mean(4),Mean(50,new(VariationKind.Table) {Points=[[0,1],[5,7]],Repeat=true}),8);
    }

    [Fact]
    public void FilesKeepVariationsAndRejectInvalidOnes()
    {
        var p=Slab(GeometryKind.Plate,new(50,Region:0) {Variation=Pulses});
        var json=CaseFile.Write(p);
        Assert.Equal(json,CaseFile.Write(CaseFile.Read(json)));
        Assert.Equal(Pulses,CaseFile.Read(json).Sources[0].Variation);
        // Files without variations stay readable by earlier versions.
        Assert.DoesNotContain("variation",CaseFile.Write(Slab(GeometryKind.Plate,new(50,Region:0))));
        foreach(var bad in new Variation[] {Pulses with {On=7},Pulses with {Period=0},new(VariationKind.Table),
            new(VariationKind.Table) {Points=[[2,1],[1,1]]},new(VariationKind.Table) {Points=[[0,1]],Repeat=true}})
            Assert.Throws<InvalidDataException>(()=>CaseFile.Read(CaseFile.Write(p with {Sources=[p.Sources[0] with {Variation=bad}]})));
    }

    [Fact]
    public void TablesCanBePasted()
    {
        double[][] expected=[[0,0],[1.5,20],[1.5,5]];
        foreach(string text in new[] {"0 0\n1.5 20\n1.5 5","time,power\r\n0,0\r\n1.5,20\r\n1.5,5\r\n","Tiempo;Potencia\n0;0\n1,5;20\n1,5;5","0\t0\n1,5\t20\n1,5\t5","[[0,0],[1.5,20],[1.5,5]]"})
            Assert.Equal(expected.SelectMany(r=>r),Variation.Parse(text).SelectMany(r=>r));
        Assert.Throws<InvalidDataException>(()=>Variation.Parse("0 0\nx 2"));
        Assert.Throws<InvalidDataException>(()=>Variation.Parse("5 0\n2 2"));
        Assert.Throws<InvalidDataException>(()=>Variation.Parse(""));
    }

    [Fact]
    public void CurveShownIsTheCurveApplied()
    {
        Assert.Equal(new double[] {2,50,2,50},Pulses.Sample(50,[0,3,4.6,10.2]));
        Assert.Equal(26d,new Variation(VariationKind.Sine) {Low=2,Period=8}.Sample(50,[2])[0],9);
        Assert.Equal(50d,new Variation(VariationKind.Decay) {Period=8,Start=5}.Sample(50,[4])[0],9);
    }
}
