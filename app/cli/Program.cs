using HeatEditor.Core;
using System.Globalization;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
try
{
    var options = args.Skip(2).ToList();
    int index = options.IndexOf("--out");
    if (args.Length < 4 || args[0] != "run" || index < 0 || index+1 >= options.Count ||
        options[index+1].StartsWith("--"))
        throw new InvalidDataException("Usage: heat run CASE.json --out DIR [--steady] [--instant SECONDS] [--vtk] [--csv] [--report]");
    string folder = options[index+1];
    options.RemoveRange(index,2);
    double? instant=null;
    int at=options.IndexOf("--instant");
    if(at>=0){
        if(!options.Contains("--steady")||at+1>=options.Count||!double.TryParse(options[at+1],out var value)||value<0||!double.IsFinite(value))
            throw new InvalidDataException("Use --steady --instant SECONDS.");
        instant=value;options.RemoveRange(at,2);
    }
    if (options.Any(x => x is not ("--steady" or "--vtk" or "--csv" or "--report")))
        throw new InvalidDataException("Unknown option.");
    using var cancel = new CancellationTokenSource();
    Console.CancelKeyPress += (_,e) => { e.Cancel = true; cancel.Cancel(); };
    var p = CaseFile.Read(File.ReadAllText(args[1]),out bool replaced,cancel.Token);
    if(instant.HasValue)p=p with{Physics=(p.Physics??new([])) with{Instant=instant}};
    if (replaced) Console.Error.WriteLine("Unknown legacy integrator. Using BDF2.");
    bool vtk = options.Contains("--vtk"), csv = options.Contains("--csv");
    var history = new FieldHistory();
    var samples = new List<(double,double[])>();
    void Record(Frame f)
    {
        if (vtk && !p.OneDimensional) history.Add(f.Time,f.Temperature);
        if (csv) samples.Add((f.Time,p.Probes.Select(q=>Export.Probe(p,f,q)).ToArray()));
    }
    Frame frame;
    if (options.Contains("--steady"))
    {
        frame = Equilibrium.Solve(p,cancel.Token);
        Record(frame);
    }
    else
    {
        using var solver = ThermalSolver.Create(p,cancel.Token);
        if (solver.Grid?.Unbounded == true && p.Options.FinalTime == 0)
            throw new ArithmeticException("Unbounded source. Set a finite end time.");
        Record(solver.Snapshot());
        do
        {
            cancel.Token.ThrowIfCancellationRequested();
            solver.Step();
            frame = solver.Snapshot();
            Record(frame);
        } while (!solver.Finished);
    }
    string Output(string name) => Path.Combine(folder,name);
    Directory.CreateDirectory(folder);
    if (csv || vtk && p.OneDimensional) Export.Field(Output("field.csv"),p,frame);
    if (csv) Export.Probes(Output("probes.csv"),p,samples);
    if (vtk && !p.OneDimensional) Export.Series(Output("series.pvd"),p,history.Frames(frame));
    if (options.Contains("--report")) Export.Report(Output("report.md"),p,frame);
    var temperatures=p.Imported is {} solid?frame.Temperature.Where((_,i)=>solid.Grid.Cells[i]>=0).ToArray():frame.Temperature;
    Console.WriteLine($"{frame.Time:G10} s, {temperatures.Length} values, maximum {temperatures.Max():G12} °C");
    if(p.Physics is {} physics){
        Console.WriteLine($"Nonlinear {physics.Nonlinear}, iterations {frame.Iterations}");
        foreach(var item in frame.Balance)Console.WriteLine($"{item.Key} {item.Value:G12} W");
        Console.WriteLine($"Residual {frame.Balance.Values.Sum()-2*frame.Balance.GetValueOrDefault("Stored"):G6} W");
        if(physics.Boundaries.Any(b=>b.Emissivity>0))Console.Error.WriteLine("Large surroundings assumed. Radiation between surfaces is omitted.");
    }
    if (frame.OutsideRange) Console.Error.WriteLine("Warning: temperature outside physical bounds or a property table.");
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return error is ArithmeticException or OperationCanceledException ? 2 : 1;
}
