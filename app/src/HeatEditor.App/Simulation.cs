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
    public List<(double Time, double Value)>[] Traces { get; private set; } = [[], []];
    readonly FieldHistory history = new();
    public int SliceIndex { get; private set; }
    public double SliceZ => Model.Nz == 1 ? 0 : (SliceIndex + .5) * Model.Cell;
    public void ShowSlice(int index) { SliceIndex = index; Changed?.Invoke(); }
    public bool HasSession => session != null;
    public bool Running => session is { Paused: false } && Frame?.Finished != true;
    public (double Min, double Max) Range
    {
        get
        {
            double lo = Model.Initial, hi = lo;
            foreach (var e in Model.Edges.Take(Model.SideCount).Skip(Model.Radial && Model.Options.InnerRadius == 0 ? 1 : 0).Where(e => e.Type != Kind.Insulated))
            {
                lo = Math.Min(lo, e.Value); hi = Math.Max(hi, e.Value);
            }
            foreach (var point in Model.Points.Where(pt => Model.Solid(pt.Position)))
            {
                lo = Math.Min(lo, point.Temperature); hi = Math.Max(hi, point.Temperature);
            }
            return (lo, Math.Max(lo + 1, hi));
        }
    }
    public double? Temperature(Position pos)
    {
        int index = Model.Index(pos);
        if (!Model.Solid(pos)) return null;
        return Frame?.Temperature[index] ??
            Model.Points.FirstOrDefault(pt => Model.Index(pt.Position) == index)?.Temperature ?? Model.Initial;
    }
    public void Reset()
    {
        session?.Cancel(); session = null; Frame = null;
        history.Clear(); SliceIndex = Math.Min(SliceIndex, Model.Nz - 1);
        Traces = Model.Probes.Select(_ => new List<(double Time, double Value)>()).ToArray();
    }
    public void Pause() { if (session != null) session.Paused = true; }
    public void Stop()
    {
        Reset();
        Changed?.Invoke();
    }
    public void Restart()
    {
        Reset();
        Toggle();
    }
    public void Toggle()
    {
        PlacingPoint = false;
        if (Running) Pause();
        else
        {
            Thermal = true;
            if (Frame?.Finished == true) Reset();
            if (session == null)
            {
                session = new Session(Model);
                RebuildTraces();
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
        history.Add(next.Time, next.Temperature);
        RebuildTraces();
        return true;
    }
    void RebuildTraces()
    {
        if (Traces.Length != Model.Probes.Length)
            Traces = Model.Probes.Select(_ => new List<(double Time, double Value)>()).ToArray();
        for (int i = 0; i < Traces.Length; i++)
        {
            var trace = Traces[i];
            trace.Clear();
            if (!HasSession && Frame == null) continue;
            var point = Model.Probes[i];
            if (!Model.Solid(point)) continue;
            int cell = Model.Index(point);
            double initial = Model.Points.FirstOrDefault(q => Model.Index(q.Position) == cell)?.Temperature ?? Model.Initial;
            trace.Add((0, initial));
            history.Sample(cell, trace);
        }
    }

    public void ChangeProbes(Position[] positions, string[] names, string[] colors)
    {
        History.UpdateProbes(positions, names, colors);
        RebuildTraces();
        Changed?.Invoke();
    }

    public void MoveProbe(int i, Position pos)
    {
        ChangeProbes(Replace(Model.Probes, i, pos), Model.ProbeNames, Model.ProbeColors);
    }
}
