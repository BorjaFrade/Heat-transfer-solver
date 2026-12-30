using HeatEditor.Core;
using static System.Math;

public class RadialExampleTests(Xunit.Abstractions.ITestOutputHelper log)
{
    static Plate Example(string id)=>CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"examples",id+".json")));
    static double Bessel(int n,double x)
    {
        // The periodic trapezoidal rule converges to machine precision here.
        double sum=0;
        for(int i=0;i<200;i++) { double t=PI*(i+.5)/200; sum+=Cos(n*t-x*Sin(t)); }
        return sum/200;
    }
    static IEnumerable<double> Roots(Func<double,double> f,int count)
    {
        for(double a=1e-6;count>0;a+=.05)
        {
            double lo=a,hi=a+.05;
            if(f(lo)*f(hi)>0) continue;
            for(int i=0;i<60;i++) { double m=(lo+hi)/2; if(f(lo)*f(m)<=0) hi=m; else lo=m; }
            count--; yield return (lo+hi)/2;
        }
    }
    static Frame Run(Plate p)
    {
        using var s=ThermalSolver.Create(p);
        Assert.True(s is RadialSolver);
        while(!s.Finished) s.Step();
        return s.Snapshot();
    }

    [Theory]
    [InlineData("rod")]
    [InlineData("ball")]
    public void SolidPartsCoolLikeTheSeries(string id)
    {
        var p=Example(id);
        var m=p.Spec(p.Base); var e=p.Get(p.Keys(-1).Single());
        double r=p.Width/2000,bi=e.H*r/m.Conductivity,fo=m.Conductivity/(m.Density*m.SpecificHeat)*p.Options.FinalTime/(r*r);
        double centre=0,surface=0;
        foreach(double z in Roots(id=="ball"?z=>z*Cos(z)-(1-bi)*Sin(z):z=>z*Bessel(1,z)-bi*Bessel(0,z),12))
        {
            double c=id=="ball"?4*(Sin(z)-z*Cos(z))/(2*z-Sin(2*z))
                :2*Bessel(1,z)/(z*(Pow(Bessel(0,z),2)+Pow(Bessel(1,z),2)));
            c*=Exp(-z*z*fo); centre+=c; surface+=c*(id=="ball"?Sin(z)/z:Bessel(0,z));
        }
        var f=Run(p with {Options=p.Options with {Dt=p.Options.FinalTime/3000}});
        var automatic=Run(p);
        double[] exact=[e.Value+(p.Initial-e.Value)*centre,e.Value+(p.Initial-e.Value)*surface];
        for(int i=0;i<2;i++)
        {
            double t=Export.Probe(p,f,p.Probes[i]);
            log.WriteLine($"{id} {p.ProbeNames[i]} {t:F4} °C, series {exact[i]:F4}");
            Assert.InRange(t,exact[i]-.03,exact[i]+.03);
            // Adaptive steps bound the error of each step, not their sum.
            Assert.InRange(Export.Probe(p,automatic,p.Probes[i]),exact[i]-.3,exact[i]+.3);
        }
    }

    [Fact]
    public void HeatedRodHasAParabolicProfile()
    {
        var p=Example("heated-rod"); var f=Equilibrium.Solve(p);
        double q=p.Sources.Single().Power,r=.01,k=15.1;
        Assert.Equal(20+q*r/2/1000,Export.Probe(p,f,p.Probes[1]),4);
        Assert.InRange(Export.Probe(p,f,p.Probes[0])-(70+q*r*r/(4*k)),-.005,.005);
        Assert.Equal(-q*PI*r*r,f.Balance["Side(0)"],3);
    }

    [Theory]
    [InlineData("pipe",79.2575,79.20534,92.999532)]
    [InlineData("insulated-pipe",149.70642,29.94233,34.358228)]
    [InlineData("hollow-sphere",13.19424,22.79006,-3.360289)]
    public void HollowPartsMatchResistancesInSeries(string id,double a,double b,double inward)
    {
        var p=Example(id); var f=Equilibrium.Solve(p);
        double hole=f.Balance[$"Side({Array.FindIndex(f.Grid!.Keys,k=>k.Shape==p.Shapes.Length-1)})"];
        log.WriteLine($"{id} {hole:F6} W, exact {inward:F6}");
        Assert.InRange(hole/inward,.99999,1.00001);
        Assert.InRange(Abs(f.Balance["Side(0)"]+hole),0,1e-6);
        Assert.InRange(Export.Probe(p,f,p.Probes[1])-b,-.0002,.0002);
        Assert.InRange(Export.Probe(p,f,p.Probes[0])-a,-.005,.005);
        Assert.InRange(Export.Probe(p,Run(p),p.Probes[1])-b,-.05,.05);
    }
}
