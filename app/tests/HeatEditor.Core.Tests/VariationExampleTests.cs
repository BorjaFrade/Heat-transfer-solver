using HeatEditor.Core;
using static System.Math;

public class VariationExampleTests(Xunit.Abstractions.ITestOutputHelper log)
{
    static Plate Example(string id)=>CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"examples",id+".json")));
    static void Run(Plate p,Action<Frame> each)
    {
        using var s=ThermalSolver.Create(p);
        while(!s.Finished) { s.Step(); each(s.Snapshot()); }
    }

    // Exact profiles for a source inside concentric layers.
    [Fact]
    public void PebbleAndFuelRodReachTheExactTemperatures()
    {
        double Layer(double k,double a,double b)=>(1/a-1/b)/(4*PI*k);
        var p=Example("pebble"); double q=p.Sources[0].Variation!.Points!.Max(r=>r[1]);
        double wall=500+q/(2500*4*PI*.03*.03),edge=wall+q*Layer(30,.025,.03),centre=edge+q/(8*PI*30*.025);
        Check(p,[centre,edge,wall]);
        p=Example("fuel-rod"); q=p.Sources[0].Variation!.Points!.Max(r=>r[1]);
        double Tube(double k,double a,double b)=>Log(b/a)/(2*PI*k);
        double a=.75,b=3.79,outer=305+q/(35000*2*PI*.00455);
        double Fuel(double r)=>outer+q*(Tube(16.5,3.87,4.55)+Tube(.28,b,3.87)+(b*b-r*r-2*a*a*Log(b/r))/(4*PI*3.4*(b*b-a*a)));
        Check(p,[Fuel(.76),Fuel(3.78),outer+q*Tube(16.5,3.88,4.55),outer]);

        void Check(Plate plate,double[] exact)
        {
            var steady=Equilibrium.Solve(plate with {Sources=[plate.Sources[0] with {Power=q,Variation=null}]});
            var peak=plate.Probes.Select(_=>double.MinValue).ToArray();
            Run(plate,f=>{ for(int i=0;i<peak.Length;i++) peak[i]=Max(peak[i],Export.Probe(plate,f,plate.Probes[i])); });
            for(int i=0;i<exact.Length;i++)
            {
                double t=Export.Probe(plate,steady,plate.Probes[i]);
                log.WriteLine($"{plate.ProbeNames[i]} {t:F3} °C, exact {exact[i]:F3}, highest in the run {peak[i]:F3}");
                Assert.InRange(t-exact[i],-.05,.05);
                Assert.InRange(peak[i]-exact[i],-.2,.2);
            }
        }
    }

    [Fact]
    public void ProcessorFollowsItsPulses()
    {
        var p=Example("processor"); var rows=new List<(double Time,double Power,double Chip)>();
        Run(p,f=>rows.Add((f.Time,f.Balance["Region(3)"],Export.Probe(p,f,p.Probes[0]))));
        Assert.True(rows.All(r=>Abs(r.Power-(r.Time%240 is >0 and <=120.0000001?35:5))<1e-9));
        Assert.True(rows.MaxBy(r=>r.Chip).Time%240<121);
    }
}
