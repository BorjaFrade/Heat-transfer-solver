using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;

namespace HeatEditor.App;

// Only the worker touches the solver. A single atomic reference publishes a
// complete field and its boundary fluxes. Discarding a session isolates old frames.
public enum Playback { RealTime, Fast, Max }

sealed class Session(Plate plate, Playback speed, bool direct)
{
    readonly CancellationTokenSource stop = new();
    public volatile int Stage;
    public volatile Frame? Latest;
    // Keep early samples even when Max finishes before the first UI poll.
    public readonly System.Collections.Concurrent.ConcurrentQueue<Frame> Early = new();
    public volatile bool Paused;
    public void Cancel() => stop.Cancel();
    public void Start() => _ = Task.Run(async () =>
    {
        try
        {
            if (direct)
            {
                Latest = Equilibrium.Solve(plate, stop.Token, n => Stage = n);
                return;
            }
            using var solver = ThermalSolver.Create(plate, stop.Token);
            var clock = Stopwatch.StartNew();
            var paint = Stopwatch.StartNew();
            int samples = 0;
            // Small cases can finish between two paints. Keep each of their first
            // steps, or the history would join the start to the end with a line.
            int size = Math.Max(1, solver.Grid?.Points.Length * plate.Nz ?? plate.Count);
            int earlyLimit = Math.Max(Math.Min(12, 4_000_000 / size), Math.Min(512, 1_000_000 / size));
            // Later changes, such as the end of a pulse, can also fall between two
            // paints. Sample the whole run evenly, with fewer fields when they are large.
            double spacing = plate.Options.FinalTime / Math.Clamp(8_000_000 / size, 1, 400), due = spacing;
            while (!stop.IsCancellationRequested)
            {
                if (Paused)
                {
                    clock.Stop(); await Task.Delay(20, stop.Token); clock.Start(); continue;
                }
                solver.Step();
                // Wait before publication, including the final frame. A long step
                // should not make simulated time jump ahead of the playback clock.
                while (speed != Playback.Max && solver.Time > clock.Elapsed.TotalSeconds * (speed == Playback.Fast ? 10 : 1))
                {
                    if (Paused) clock.Stop(); else clock.Start();
                    await Task.Delay(5, stop.Token);
                }
                if (stop.IsCancellationRequested) break;
                bool emit = paint.Elapsed.TotalMilliseconds >= 1000.0 / 30 || solver.Finished;
                bool sample = spacing > 0 && solver.Time >= due;
                if (sample) due = solver.Time + spacing;
                if (emit || sample || samples < earlyLimit)
                {
                    var next = solver.Snapshot();
                    if (emit) { Latest = next; paint.Restart(); }
                    else Early.Enqueue(next);
                    samples++;
                    if (next.Finished) break;
                }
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
    public bool Direct { get; private set; }
    public int Stage => session?.Stage ?? 0;
    public void StartMode(bool direct)
    {
        Direct = direct;
        Restart();
    }
    public Playback Speed { get; set; } = Playback.Max;
    [ObservableProperty] private Frame? frame;
    public List<(double Time, double Value)>[] Traces { get; private set; } = [[], []];
    readonly FieldHistory history = new();
    public Frame[] Retained(Frame current) => history.Frames(current);
    public int SliceIndex { get; private set; }
    public double SliceZ => Model.Options.Geometry!=GeometryKind.Block ? 0 : (SliceIndex + .5) * Model.Dz;
    public void ShowSlice(int index) { SliceIndex = index; Changed?.Invoke(); }
    public bool HasSession => session != null;
    public bool Running => session is { Paused: false } && Frame?.Finished != true;
    (double Min, double Max) seen = (double.PositiveInfinity, double.NegativeInfinity);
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
            // Keep one scale for the whole run, also after the part cools down.
            lo = Math.Min(lo, seen.Min); hi = Math.Max(hi, seen.Max);
            if (Frame is { Error: null } activeFrame) { lo = Math.Min(lo, activeFrame.Temperature.Min()); hi = Math.Max(hi, activeFrame.Temperature.Max()); }
            return (lo, Math.Max(lo + 1, hi));
        }
    }
    public double? Temperature(Position pos)
    {
        if (Frame?.Grid is { } grid) return grid.Probe(pos, Model.Slice(pos.Z))?.Invoke(Frame.Temperature);
        int index = Model.Index(pos);
        if (!Model.Solid(pos)) return null;
        return Frame?.Temperature[index] ??
            Model.Points.FirstOrDefault(pt => Model.Index(pt.Position) == index)?.Temperature ?? Model.Initial;
    }
    public void Reset()
    {
        session?.Cancel(); session = null; Frame = null;
        InvalidateGrid();
        seen = (double.PositiveInfinity, double.NegativeInfinity);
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
        CancelDrawing(); PlacingPoint = false;
        if (Running && Direct) { Stop(); return; }
        if (Running) Pause();
        else
        {
            Thermal = true;
            if (Frame?.Finished == true) Reset();
            if (session == null)
            {
                building?.Cancel();
                session = new Session(Model, Speed, Direct);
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
        // The worker may already have queued steps after the one shown now.
        while (session!.Early.TryPeek(out var sample) && sample.Time < next.Time && session.Early.TryDequeue(out sample)) Record(sample);
        bool firstGrid = Frame?.Grid == null && next.Grid != null;
        Frame = next;
        Record(next);
        if (firstGrid) Changed?.Invoke();
        return true;
    }
    // FieldHistory may discard frames. Existing probes keep every sample
    // consumed by the chart, including the early worker frames.
    void Record(Frame sample)
    {
        if (Direct || sample.Error != null) return;
        history.Add(sample.Time, sample.Temperature);
        seen = (Math.Min(seen.Min, sample.Temperature.Min()), Math.Max(seen.Max, sample.Temperature.Max()));
        for (int i=0; i<Traces.Length; i++)
        {
            var point = Model.Probes[i];
            if (!Model.Solid(point)) continue;
            double? t = sample.Grid == null ? sample.Temperature[Model.Index(point)]
                : sample.Grid.Probe(point, Model.Slice(point.Z))?.Invoke(sample.Temperature);
            if (t.HasValue) Traces[i].Add((sample.Time,t.Value));
            else Traces[i].Clear();
        }
    }
    void RebuildTraces()
    {
        if (Traces.Length != Model.Probes.Length)
            Traces = Model.Probes.Select(_ => new List<(double Time, double Value)>()).ToArray();
        for (int i = 0; i < Traces.Length; i++)
        {
            var trace = Traces[i];
            trace.Clear();
            if (Direct || !HasSession && Frame == null) continue;
            var point = Model.Probes[i];
            if (!Model.Solid(point)) continue;
            int cell = Model.Index(point);
            double initial = Model.Points.FirstOrDefault(q => Model.Index(q.Position) == cell)?.Temperature ?? Model.Initial;
            trace.Add((0, initial));
            if (Frame?.Grid is { } grid)
            {
                if (grid.Probe(point, Model.Slice(point.Z)) is { } sample) history.Sample(sample, trace);
                else trace.Clear();
            }
            else history.Sample(cell, trace);
        }
    }

    public void ChangeProbes(Position[] positions, string[] names, string[] colors)
    {
        var old = Model.Probes;
        var saved = Traces;
        Traces = [];
        History.UpdateProbes(positions, names, colors);
        RebuildTraces();
        for (int i=0; i<positions.Length; i++)
        {
            int index=Array.IndexOf(old,positions[i]);
            if (index >= 0 && index < saved.Length) Traces[i] = saved[index];
        }
        Changed?.Invoke();
    }

    public void MoveProbe(int i, Position pos)
    {
        ChangeProbes(Replace(Model.Probes, i, pos), Model.ProbeNames, Model.ProbeColors);
    }
}
