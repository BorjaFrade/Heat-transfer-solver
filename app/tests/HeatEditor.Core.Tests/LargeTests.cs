using HeatEditor.Core;
using System.Diagnostics;
using Xunit.Abstractions;

public class LargeTests(ITestOutputHelper log)
{
    static Plate Wall(double size) => new(size,size,1,Material.Steel,0,[],
        [new(Kind.Temperature,10),new(Kind.Temperature,20),new(),new(),new(),new()],[]);

    [Fact]
    public void CancelDuringCG()
    {
        using var cancel = new CancellationTokenSource();
        var clock = new Stopwatch();
        Assert.Throws<OperationCanceledException>(() => Equilibrium.Solve(Wall(128),cancel.Token,
            stage => { if (stage == 6) { clock.Start(); cancel.Cancel(); } },LinearMethod.CG));
        log.WriteLine($"Cancellation {clock.Elapsed.TotalMilliseconds} ms");
        Assert.True(clock.IsRunning && clock.Elapsed.TotalSeconds < .2);
    }

    [Fact]
    [Trait("Category","Large")]
    public void LargePlate()
    {
        if (Environment.GetEnvironmentVariable("HEATSIM_LARGE") != "1") return;
        var clock=Stopwatch.StartNew();
        var f=Equilibrium.Solve(Wall(512));
        log.WriteLine($"{f.Temperature.Length} nodes, {clock.Elapsed.TotalSeconds} s");
        Assert.InRange(f.Temperature.Length,500000,1000000);
        Assert.Equal(15,f.Grid!.Probe(new(256,256),0)!(f.Temperature),6);
    }
}
