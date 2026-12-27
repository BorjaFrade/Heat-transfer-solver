namespace HeatEditor.Core;

public record Frame(double Time, double Rate, double[] Temperature, double[] Flux)
{
    public bool Steady => Rate < 2e-3;
}

public interface IThermalSolver
{
    double Time { get; }
    double StepSize { get; }
    double Rate { get; }
    void Step();
    Frame Snapshot();
}

public sealed class Solver : IThermalSolver
{
    public static double K(Material m) => m switch { Material.Steel => 45, Material.Copper => 400, Material.Aluminum => 205, _ => 0 };
    public static double Capacity(Material m) => m switch { Material.Steel => 3.75e6, Material.Copper => 3.45e6, Material.Aluminum => 2.42e6, _ => 0 };
    readonly int nx;
    double[] current, next;
    readonly double[] left, right, up, down, source, loss;
    readonly List<(int Cell, int Edge, double G, double T)> faces = [];
    public double Time { get; private set; }
    public double StepSize { get; }
    public double Rate { get; private set; } = double.PositiveInfinity;

    public Solver(Plate plate, double[]? initial = null)
    {
        nx = plate.Nx;
        int n = nx * plate.Ny;
        double dx = plate.Cell / 1000;
        current = initial?.ToArray() ?? Enumerable.Repeat(plate.Initial, n).ToArray();
        if (current.Length != n) throw new ArgumentException(nameof(initial));
        next = new double[n];
        left = new double[n]; right = new double[n]; up = new double[n]; down = new double[n];
        source = new double[n]; loss = new double[n];
        var material = new Material[n];
        for (int p = 0; p < n; p++)
            material[p] = plate.At((p % nx + 0.5) * plate.Cell, (p / nx + 0.5) * plate.Cell);

        // Conductances are per metre of depth. Store boundary faces separately
        // so their physical fluxes remain available after scaling the stencil.
        double Face(int p, int q, int side, bool exterior)
        {
            double k = K(material[p]);
            if (!exterior)
            {
                double other = K(material[q]);
                return 2 * k * other / (k + other);
            }
            var e = plate.Edges[side];
            double g = e.Type switch
            {
                Kind.Temperature => 2 * k,
                Kind.Convection => e.H * dx / (1 + e.H * dx / (2 * k)),
                _ => 0
            };
            if (g > 0) faces.Add((p, side, g, e.Value));
            loss[p] += g;
            source[p] += g * e.Value;
            return 0;
        }
        double limit = double.PositiveInfinity;
        for (int p = 0; p < n; p++)
        {
            if (material[p] == Material.Void) continue;
            left[p] = Face(p, p - 1, 0, p % nx == 0);
            right[p] = Face(p, p + 1, 1, p % nx == nx - 1);
            up[p] = Face(p, p - nx, 2, p < nx);
            down[p] = Face(p, p + nx, 3, p >= n - nx);
            double sum = left[p] + right[p] + up[p] + down[p] + loss[p];
            if (sum > 0) limit = Math.Min(limit, Capacity(material[p]) * dx * dx / sum);
        }
        StepSize = double.IsInfinity(limit) ? 0.01 : 0.9 * limit;
        for (int p = 0; p < n; p++)
        {
            if (material[p] == Material.Void) continue;
            double f = StepSize / (Capacity(material[p]) * dx * dx);
            left[p] *= f; right[p] *= f; up[p] *= f; down[p] *= f; source[p] *= f; loss[p] *= f;
        }
    }

    // All reads use the previous field. No allocation or UI callbacks in the step.
    public void Step()
    {
        double max = 0;
        var t = current;
        for (int p = 0; p < t.Length; p++)
        {
            double v = t[p], delta = source[p] - loss[p] * v;
            if (left[p] != 0) delta += left[p] * (t[p - 1] - v);
            if (right[p] != 0) delta += right[p] * (t[p + 1] - v);
            if (up[p] != 0) delta += up[p] * (t[p - nx] - v);
            if (down[p] != 0) delta += down[p] * (t[p + nx] - v);
            next[p] = v + delta;
            max = Math.Max(max, Math.Abs(delta));
        }
        (current, next) = (next, current);
        Time += StepSize;
        Rate = max / StepSize;
    }
    public Frame Snapshot()
    {
        var flux = new double[4];
        foreach (var f in faces) flux[f.Edge] += f.G * (f.T - current[f.Cell]);
        return new(Time, Rate, current.ToArray(), flux);
    }
}
