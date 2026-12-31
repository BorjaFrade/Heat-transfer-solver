using System.Globalization;
using System.Text.Json;
using HeatEditor.Core;

public class RawDataTests
{
    static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);
    static Plate Part(GeometryKind kind) => new(60, 30, 5, Material.Steel, 20, [new(true, 30, 15, 5, 0, Material.Void)],
        [new(Kind.Convection, 20, 30), new(Kind.Temperature, 90), new(), new(), new(), new()], [new(10, 10), new(50, 15)])
    { Thickness = 10, Options = new() { Geometry = kind, FinalTime = 20, SteadyTolerance = 0, Layers = 2, DepthMm = 10 } };

    static List<Frame> Direct(Plate p)
    {
        using var s = ThermalSolver.Create(p);
        var frames = new List<Frame> { s.Snapshot() };
        while (!s.Finished) { s.Step(); frames.Add(s.Snapshot()); }
        return frames;
    }

    [Theory]
    [InlineData(GeometryKind.Bar)]
    [InlineData(GeometryKind.Plate)]
    [InlineData(GeometryKind.Block)]
    public void CsvHasEveryStepAndNode(GeometryKind kind)
    {
        var p = kind == GeometryKind.Bar ? Part(kind) with { Shapes = [], Probes = [new(10, 15), new(50, 15)] } : Part(kind);
        var frames = Direct(p);
        string folder = Path.Combine(Path.GetTempPath(), "heatsim-raw-" + Guid.NewGuid());
        try
        {
            Assert.Equal(frames.Count, new RawData(p) { AllNodes = true }.Write(folder, frames[^1].Time, false));
            string[][] Rows(string name) => File.ReadAllLines(Path.Combine(folder, name)).Select(l => l.Split(',')).ToArray();
            var nodes = Rows("nodes.csv")[1..]; var field = Rows("temperatures.csv"); var steps = Rows("steps.csv");
            Assert.Equal(RawData.Nodes(p, frames[0].Grid).Count(), nodes.Length);
            Assert.Equal(nodes.Select(n => n[0]).ToArray(), field[0][2..]);
            Assert.Equal(frames.Count + 1, field.Length);
            Assert.Equal(frames.Count + 1, steps.Length);
            for (int k = 0; k < frames.Count; k++)
            {
                Assert.Equal(frames[k].Time, D(field[k + 1][1]));
                Assert.Equal(k, int.Parse(steps[k + 1][0]));
                for (int j = 0; j < nodes.Length; j++) Assert.Equal(frames[k].Temperature[int.Parse(nodes[j][0])], D(field[k + 1][j + 2]));
                Assert.Equal(Export.Probe(p, frames[k], p.Probes[1]), D(steps[k + 1][6]));
            }
            Assert.Equal(kind != GeometryKind.Bar, File.Exists(Path.Combine(folder, "elements.csv")));
            if (kind != GeometryKind.Bar)
            {
                var known = nodes.Select(n => n[0]).ToHashSet();
                var elements = Rows("elements.csv")[1..];
                Assert.True(elements.Length > 10 && elements.All(e => e[..3].All(known.Contains)));
            }
            Assert.Equal(CaseFile.Write(p), File.ReadAllText(Path.Combine(folder, "case.json")));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void JsonAndThinning()
    {
        var p = Part(GeometryKind.Plate);
        var frames = Direct(p);
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            int written = new RawData(p) { AllNodes = true, Every = 4, Format = RawFormat.Json }.Write(path, frames[^1].Time, false);
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var root = json.RootElement;
            var steps = root.GetProperty("steps").EnumerateArray().ToArray();
            Assert.Equal(written, steps.Length);
            Assert.Equal((frames.Count - 1 + 3) / 4 + 1, written);
            Assert.Equal(frames[4].Time, steps[1].GetProperty("time").GetDouble());
            Assert.Equal(frames[^1].Time, steps[^1].GetProperty("time").GetDouble());
            Assert.Equal(root.GetProperty("nodes").GetArrayLength(), steps[0].GetProperty("temperatures").GetArrayLength());
            Assert.Equal(CaseFile.Write(p), CaseFile.Write(CaseFile.Read(root.GetProperty("case").GetRawText())));
            Assert.Contains(steps[1].GetProperty("balance").EnumerateObject(), b => b.Name == "Side 2 of the part");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ProbesOnlySteadyAndPaused()
    {
        var p = Part(GeometryKind.Plate);
        string folder = Path.Combine(Path.GetTempPath(), "heatsim-raw-" + Guid.NewGuid());
        try
        {
            Assert.Equal(1, new RawData(p).Write(folder, 0, true));
            Assert.True(!File.Exists(Path.Combine(folder, "temperatures.csv")));
            Assert.Equal(2, File.ReadAllLines(Path.Combine(folder, "steps.csv")).Length);
            // A run stopped by the user ends at the same step.
            var frames = Direct(p);
            Assert.Equal(6, new RawData(p).Write(folder, frames[5].Time, false));
        }
        finally { Directory.Delete(folder, true); }
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => new RawData(p).Write(folder, 20, false, null, cancel.Token));
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
    }
}
