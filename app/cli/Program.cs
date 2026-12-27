using System;
using System.Runtime.InteropServices;
using System.Globalization;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("en-US");
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.DefaultThreadCurrentCulture;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: Heat CASE.json NEW.csv | Heat --plot RESULTS.csv");
    return 1;
}

if (args[0] != "--plot")
{
    int status = Native.heat_run(args[0], args[1], (step, total) =>
    {
        if (step == total || step % (total / 10 + 1) == 0)
            Console.WriteLine($"Step {step}/{total}");
    });
    if (status != 0) return status;
}
try
{
    ResultPlot.Save(args[1]);
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine($"Plot failed: {error.Message}");
    return 1;
}

static class Native
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void Progress(nuint step, nuint total);

    [DllImport("heat_solver_rs", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int heat_run(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string input,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string output,
        Progress progress);
}
