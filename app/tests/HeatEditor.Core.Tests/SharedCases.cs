using HeatEditor.Core;

public class SharedCases
{
    static Plate Read(string id) => CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"examples",id+".json")));

    [Fact]
    public void SectionAndTimeArePreserved()
    {
        var p = Read("three-cell");
        Assert.Equal(100, p.BarAreaMm2);
        Assert.Equal(p.BarAreaMm2, CaseFile.Read(CaseFile.Write(p)).BarAreaMm2);
        using var s = new Solver(p);
        s.Step();
        Assert.Equal(80, s.Snapshot().Flux.Sum(), 8);
        s.Step();
        Assert.Equal(2,s.Time);
        Assert.Equal(72.25,s.Snapshot().Temperature[0],8);
        Assert.Null(Read("chip").BarAreaMm2);
    }

    [Theory]
    [InlineData("bar")]
    [InlineData("plate")]
    [InlineData("block")]
    public void DesktopMatchesConsole(string id)
    {
        var p=Read(id);
        using IThermalSolver solver=p.OneDimensional?new Solver(p):new PlanarSolver(p);
        while (!solver.Finished) solver.Step();
        var frame=solver.Snapshot();
        Assert.Equal(p.Options.FinalTime,frame.Time);
        if (id=="bar") Assert.Equal(43.91633056,Export.Probe(p,frame,p.Probes[0]),7);
        // CI generates the console output in a fresh directory first.
        if (Environment.GetEnvironmentVariable("HEATSIM_CLI_RESULTS") is { } dir)
        {
            string file=Path.GetTempFileName();
            try
            {
                Export.Field(file,p,frame);
                Assert.Equal(File.ReadAllText(Path.Combine(dir,id,"field.csv")),File.ReadAllText(file));
            }
            finally { File.Delete(file); }
        }
    }
}
