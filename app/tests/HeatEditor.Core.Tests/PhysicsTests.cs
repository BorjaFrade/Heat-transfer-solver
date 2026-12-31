using HeatEditor.Core;
using static System.Math;

public class PhysicsTests(Xunit.Abstractions.ITestOutputHelper log)
{
    static Plate Bar(int n=10)=>new(100,10,100.0/n,Material.Steel,20,[],
        [new(),new(),new(),new(),new(),new()],[new(50,5)])
    {Options=new(){Geometry=GeometryKind.Bar,FinalTime=2,Dt=.3,SteadyTolerance=0},Physics=new([])};
    static Variation Table(params double[][] rows)=>new(VariationKind.Table){Points=rows};
    static Frame Run(Plate p)
    {
        using var s=ThermalSolver.Create(p);
        for(int i=0;i<100000&&!s.Finished;i++)s.Step();
        Assert.True(s.Finished);
        return s.Snapshot();
    }

    [Theory]
    [InlineData(Integrator.BDF2)]
    [InlineData(Integrator.BDF3)]
    public void Jump(Integrator scheme)
    {
        var p=Bar();
        p=p with {Physics=new([new(0,Table([0,20],[1,20],[1,100],[2,100]))]),Options=p.Options with{Scheme=scheme}};
        p.Edges[0]=new(Kind.Temperature);
        using var s=ThermalSolver.Create(CaseFile.Read(CaseFile.Write(p)));
        while(s.Time<1)s.Step();
        Assert.Equal(1,s.Time,12);
        Assert.Equal(20,s.Snapshot().Temperature[0],10);
        double last=20;
        while(!s.Finished){
            s.Step();var f=s.Snapshot();
            Assert.InRange(f.Temperature[0],last,100);
            last=f.Temperature[0];
            Assert.InRange(Abs(f.Balance.Values.Sum()-2*f.Balance["Stored"]),0,1e-5);
        }
        Assert.True(last>20);
    }

    [Fact]
    public void PeriodicBar()
    {
        const double period=10,omega=2*PI/period;
        double delta=Sqrt(2*45/3.75e6/omega);
        var p=Bar(400);
        p.Edges[0]=new(Kind.Temperature);
        var v=Table(Enumerable.Range(0,201).Select(i=>new[]{i*.05,20+Sin(i*omega*.05)}).ToArray()) with {Repeat=true};
        using var s=ThermalSolver.Create(p with {Physics=new([new(0,v)]),Options=p.Options with{Dt=.05,FinalTime=100}});
        double x=0,y=0;
        while(!s.Finished){
            s.Step();
            if(s.Time>90.00001){
                double t=s.Snapshot().Temperature[24]-20;
                x+=t*Sin(s.Time*omega)/100;y-=t*Cos(s.Time*omega)/100;
            }
        }
        double lag=.006125/delta,err=Abs(Sqrt(x*x+y*y)*Exp(lag)-1);
        log.WriteLine($"Amplitude {err:E4}, phase {Atan2(y,x)-lag:E4}");
        Assert.True(err<.01);Assert.True(Abs(Atan2(y,x)-lag)<.01);
    }

    [Fact]
    public void FilmChanges()
    {
        var p=Bar(20);
        p.Edges[0]=new(Kind.Convection,80);
        foreach(var method in new[]{LinearMethod.Cholesky,LinearMethod.CG}){
            var timer=System.Diagnostics.Stopwatch.StartNew();
            var f=Run(p with{Options=p.Options with{Method=method,Dt=.001},Physics=new([new(0,Film:Table([0,10],[2,100]))])});
            log.WriteLine($"{method} {timer.Elapsed.TotalMilliseconds} ms");
            Assert.True(f.Temperature[0]>20);
        }
    }

    [Theory]
    [InlineData(GeometryKind.Bar)]
    [InlineData(GeometryKind.Plate)]
    public void ContactWall(GeometryKind kind)
    {
        const double rc=.002;
        var p=Bar(20);
        p.Edges[0]=new(Kind.Temperature,100);p.Edges[1]=new(Kind.Temperature,0);
        p=p with{Shapes=[new(false,50,0,50,10,Material.Copper)],Thickness=10,
            Options=p.Options with{Geometry=kind},Physics=new([],Contacts:[new(0,1,rc)])};
        var f=Equilibrium.Solve(p);
        double q=100/(.05/45+rc+.05/400);
        double flux=f.Balance.Values.Max()/(kind==GeometryKind.Bar?1:.0001);
        log.WriteLine($"Contact {kind} {flux/q-1:E5}");
        Assert.True(Abs(flux/q-1)<1e-6);
        if(f.Grid is {} grid){
            var t=grid.Points.Select((pt,i)=>(pt,i)).Where(x=>Abs(x.pt[0]-.05)<1e-9).Select(x=>f.Temperature[x.i]).ToArray();
            Assert.True(Abs((t.Max()-t.Min())/(q*rc)-1)<1e-6);
        }else Assert.True(Abs((f.Temperature[9]-f.Temperature[10])/q-.0025/45-.0025/400-rc)<1e-9);
    }

    [Fact]
    public void DirectionalPlate()
    {
        double Flux(bool vertical,double x,double y){
            var p=Bar() with{Height=100,Thickness=10,Options=new(){Geometry=GeometryKind.Plate},
                Physics=new([],Axes:new(){[0]=[x,y,45]})};
            p.Edges[vertical?2:0]=new(Kind.Temperature,100);
            p.Edges[vertical?3:1]=new(Kind.Temperature,0);
            return Equilibrium.Solve(p).Balance.Values.Max();
        }
        double a=Flux(false,25,5),b=Flux(true,25,5),c=Flux(true,5,25);
        log.WriteLine($"Directional flux {a:G15} {b:G15} {c:G15}");
        Assert.Equal(25,a,8);Assert.Equal(5,b,8);Assert.Equal(a,c,8);
        Assert.Throws<InvalidDataException>(()=>new ThermalPhysics([],Axes:new(){[0]=[1,2,3]}).Validate(Bar() with{Options=new(){Geometry=GeometryKind.Sphere}}));
    }
    [Theory]
    [InlineData(1.0)]
    [InlineData(.01)]
    public void Enthalpy(double dt)
    {
        var p=Bar(1);
        p=p with{Sources=[new(7854*4000,Region:-1)],Physics=new([],Properties:new(){[0]=new(C:[[0,400],[200,800]])}),
            Options=p.Options with{Dt=dt}};
        var f=Run(p);
        double exact=Sqrt(220*220+80000)-200;
        log.WriteLine($"Enthalpy dt {dt} error {f.Temperature[0]-exact:E5}");
        Assert.Equal(exact,f.Temperature[0],8);
        Assert.Equal(7854*4000,f.Balance["Stored"],2);
        var semi=Run(p with{Options=p.Options with{Scheme=Integrator.SemiImplicit}});
        Assert.True(semi.Balance["Stored"]>7854*4000);
        var bad=p with{Physics=p.Physics! with{IterationLimit=1}};
        Assert.Contains("did not converge",Assert.Throws<ArithmeticException>(()=>Run(bad)).Message);
    }
    [Fact]
    public void Kirchhoff()
    {
        double Error(int n){
            var p=Bar(n);
            p.Edges[0]=new(Kind.Temperature,100);p.Edges[1]=new(Kind.Temperature,0);
            var f=Equilibrium.Solve(p with{Physics=new([],Properties:new(){[0]=new(K:[[0,10],[100,20]])})});
            double err=f.Temperature.Select((v,i)=>Abs(v-(Sqrt(10000+30000*(1-(i+.5)/n))-100))).Max();
            log.WriteLine($"Kirchhoff n={n} Linf {err:E4} flux {f.Balance.Values.Max():G12}");
            Assert.True(Abs(f.Balance.Values.Max()/15000-1)<.01);
            return err;
        }
        Assert.InRange(Error(20)/Error(40),3.5,4.5);
    }
}
