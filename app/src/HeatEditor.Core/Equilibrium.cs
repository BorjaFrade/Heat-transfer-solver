using System.Runtime.InteropServices;

namespace HeatEditor.Core;

public static class Equilibrium
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void Progress(nuint stage);
    [DllImport("heat_solver_rs")]
    static extern int hs_steady(NativeSession session, PlanarHandle.Flag flag, Progress report);
    [DllImport("heat_solver_rs")]
    static extern int hs_planar_steady(PlanarHandle session, PlanarHandle.Flag flag, Progress report);

    public static Frame Solve(Plate plate, CancellationToken token = default, Action<int>? progress = null,
        LinearMethod? method = null)
    {
        token.ThrowIfCancellationRequested();
        using var flag = PlanarHandle.hs_flag();
        using var registration = token.Register(() => PlanarHandle.hs_cancel(flag));
        void Report(nuint stage)
        {
            try { progress?.Invoke((int)stage); }
            catch { PlanarHandle.hs_cancel(flag); }
        }
        var selected = method ?? (plate.Nz > 1 ? LinearMethod.CG : LinearMethod.Cholesky);
        var p = plate with { Options = plate.Options with { Scheme = Integrator.Implicit, Method = selected,
            // The equilibrium of a repeating source uses its mean and needs no final time.
            FinalTime = plate.Endless ? 1 : plate.Options.FinalTime } };
        using var solver = ThermalSolver.Create(p,token);
        if((solver is RadialSolver round?round.Cells:solver) is PhysicsSolver physics){
            physics.Advance(p.Physics!.Instant??(p.Physics.Tables().Any()||p.Sources.Any(s=>s.Variation!=null)
                ?throw new InvalidDataException("Choose a time for the steady solution."):0));
            return solver.Snapshot() with {Steady=true,Rate=0,Dt=0};
        }
        var radial = solver as RadialSolver;
        var code = (solver as Solver ?? radial?.Cells as Solver) is { } cells ? hs_steady(cells.Handle, flag, Report)
            : hs_planar_steady(((PlanarSolver)solver).Handle, flag, Report);
        token.ThrowIfCancellationRequested();
        if (code > 0) throw new InvalidDataException($"Solid region containing node {code} needs a fixed temperature or convection.");
        if (code != 0) throw new ArithmeticException("Steady solution failed.");
        var frame = radial?.Read(true) ?? solver.Snapshot();
        return frame with { Steady = true, Rate = 0, Dt = 0, Balance = solver is PlanarSolver mesh
            ? mesh.Handle.Read<Dictionary<string,double>>(true) : frame.Balance };
    }
}
