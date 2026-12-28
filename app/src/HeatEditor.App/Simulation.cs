using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;

namespace HeatEditor.App;

// Only the worker touches the solver. A single atomic reference publishes a
// complete field and its boundary fluxes. Discarding a session isolates old frames.
sealed class Session(Plate plate)
{
    readonly CancellationTokenSource stop = new();
    public volatile Frame? Latest;
    public volatile bool Paused;
    public void Cancel() => stop.Cancel();
    public void Start() => _ = Task.Run(async () =>
    {
        try
        {
            using IThermalSolver solver = new Solver(plate);
            var clock = Stopwatch.StartNew();
            while (!stop.IsCancellationRequested)
            {
                if (Paused) { await Task.Delay(20, stop.Token); continue; }
                clock.Restart();
                double until = solver.Time + (plate.Options.FinalTime > 0 ? Math.Min(.6, Math.Max(solver.StepSize, plate.Options.FinalTime / 100)) : .6);
                do
                {
                    solver.Step();
                } while (solver.Time < until && !solver.Finished && !stop.IsCancellationRequested &&
                    !Paused && clock.ElapsedMilliseconds < 22);
                Latest = solver.Snapshot();
                if (Latest.Finished) break;
                int delay = 33 - (int)clock.ElapsedMilliseconds;
                if (delay > 0) await Task.Delay(delay, stop.Token);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception e)
        {
            var previous = Latest ?? new Frame(0, 0, Enumerable.Repeat(plate.Initial, plate.Count).ToArray(), new double[6], false, false, 0);
            Latest = previous with { Error = e.Message };
        }
    });
}

public partial class EditorViewModel
{
    Session? session;
    [ObservableProperty] private Frame? frame;
    public readonly List<(double Time, double Value)>[] Traces = [[], []];
    public bool Running => session is { Paused: false } && Frame?.Steady != true;
    public (double Min, double Max) Range
    {
        get
        {
            double lo = Model.Initial, hi = lo;
            foreach (var e in Model.Edges.Where(e => e.Type != Kind.Insulated))
            {
                lo = Math.Min(lo, e.Value); hi = Math.Max(hi, e.Value);
            }
            return (lo, Math.Max(lo + 1, hi));
        }
    }
    public double? Temperature(Position pos)
    {
        int index = Model.Index(pos);
        if (Model.At((index % Model.Nx + .5) * Model.Cell, (index / Model.Nx + .5) * Model.Cell) == Material.Void) return null;
        return Frame?.Temperature[index] ?? Model.Initial;
    }
    public void Reset()
    {
        session?.Cancel(); session = null; Frame = null;
        foreach (var trace in Traces) trace.Clear();
    }
    public void Pause() { if (session != null) session.Paused = true; }
    public void Toggle()
    {
        if (Running) Pause();
        else
        {
            Thermal = true;
            if (Frame?.Steady == true) Reset();
            if (session == null)
            {
                Sample(0); Sample(1);
                session = new Session(Model);
                session.Start();
            }
            else session.Paused = false;
        }
        Changed?.Invoke();
    }
    public bool Poll()
    {
        var next = session?.Latest;
        if (next == null || next == Frame) return false;
        Frame = next;
        Sample(0); Sample(1);
        return true;
    }
    void Sample(int i)
    {
        var points = Traces[i];
        if (Temperature(Model.Probes[i]) is not double temp) return;
        double time = Frame?.Time ?? 0;
        if (points.Count == 0 || points[^1].Time < time) points.Add((time, temp));
        if (points.Count > 2048)
        {
            for (int j = 0; j < 1024; j++) points[j] = points[2 * j];
            points.RemoveRange(1024, 1024);
        }
    }
    public void MoveProbe(int i, Position pos)
    {
        Model.Probes[i] = pos;
        Traces[i].Clear(); Sample(i);
        Changed?.Invoke();
    }
}
