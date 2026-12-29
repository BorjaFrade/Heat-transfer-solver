namespace HeatEditor.Core;

public record MeshReading(string Name, double Coarse, double Normal, double Fine)
{
    // Use Richardson extrapolation only for monotone, contracting differences.
    public double Estimate
    {
        get
        {
            double a = Normal - Coarse, b = Fine - Normal;
            return a*b > 0 && Math.Abs(b) < Math.Abs(a) ? Math.Abs(b*b/(a-b)) : Math.Max(Math.Abs(a), Math.Abs(b));
        }
    }
}

public static class MeshStudy
{
    public static MeshReading[] Check(Plate model, CancellationToken token = default)
    {
        Dictionary<string,double> Sample(MeshLevel level, double scale)
        {
            token.ThrowIfCancellationRequested();
            var p = model with {
                Cell = model.OneDimensional ? model.Cell / scale : model.Cell,
                Options = model.Options with {
                    Level = level, DepthMm = model.Options.Geometry == GeometryKind.Block ? model.Depth : model.Options.DepthMm,
                    Layers = Math.Max(1, (int)Math.Ceiling(model.Nz * scale))
                }
            };
            p.Options.Validate(p);
            using IThermalSolver s = p.OneDimensional ? new Solver(p) : new PlanarSolver(p, token);
            if (s is PlanarSolver planar && planar.Grid.Unbounded && p.Options.FinalTime == 0)
                throw new InvalidOperationException("Set a final time for an isolated heat source.");
            while (!s.Finished) { token.ThrowIfCancellationRequested(); s.Step(); }
            var f = s.Snapshot();
            var values = new Dictionary<string,double> { ["Tmax"] = f.Temperature.Where(double.IsFinite).Max() };
            for (int i = 0; i < p.Probes.Length; i++)
            {
                var q = p.Probes[i];
                values[$"T[{i+1}]"] = f.Grid == null ? f.Temperature[p.Index(q)] :
                    f.Grid.Probe(q,p.Slice(q.Z))?.Invoke(f.Temperature) ?? double.NaN;
            }
            if (f.Grid == null)
                for (int i = 0; i < 2; i++) values[$"Side({i})"] = f.Flux[i];
            else
                foreach (var pair in f.Balance)
                    if (pair.Key.StartsWith("Side(") || pair.Key.StartsWith("Face(")) values[pair.Key] = pair.Value;
            return values;
        }
        var a = Sample(MeshLevel.Coarse,.5);
        var b = Sample(MeshLevel.Normal,1);
        var c = Sample(MeshLevel.Fine,2);
        return a.Keys.Union(b.Keys).Union(c.Keys).Select(k => new MeshReading(k,
            a.GetValueOrDefault(k,double.NaN), b.GetValueOrDefault(k,double.NaN), c.GetValueOrDefault(k,double.NaN))).ToArray();
    }
}
