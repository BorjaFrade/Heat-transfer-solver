using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HeatEditor.Core;

public enum VariationKind { Table, Pulses, Sine, Decay }

/// How a heat source changes with time. Every value uses the units of the
/// source and `Source.Power` applies when the source is fully on. A table gives
/// all of them. Times are in seconds.
public sealed record Variation(VariationKind Type)
{
    const JsonIgnoreCondition Unused = JsonIgnoreCondition.WhenWritingDefault;
    /// Power outside the pulses, at the bottom of the sine or after the decay.
    [JsonIgnore(Condition = Unused)] public double Low { get; init; }
    /// Cycle length. For a decay it is the time constant.
    [JsonIgnore(Condition = Unused)] public double Period { get; init; }
    /// Length of each pulse.
    [JsonIgnore(Condition = Unused)] public double On { get; init; }
    [JsonIgnore(Condition = Unused)] public double Start { get; init; }
    /// [time, power] rows joined by straight lines. A repeated time is a jump.
    [JsonIgnore(Condition = Unused)] public double[][]? Points { get; init; }
    [JsonIgnore(Condition = Unused)] public bool Repeat { get; init; }

    [JsonIgnore] public bool Periodic => Type is VariationKind.Pulses or VariationKind.Sine || Type == VariationKind.Table && Repeat;
    /// Time after which the power is constant.
    internal double End => Periodic ? double.PositiveInfinity : Type == VariationKind.Table ? Points![^1][0] : Start + 20 * Period;
    /// A useful span for a drawing of the curve.
    [JsonIgnore] public double Span => Type switch
    {
        VariationKind.Table => Math.Max(1e-6, Points![^1][0] * (Repeat ? 3 : 1.1)),
        VariationKind.Decay => Start + 6 * Period,
        _ => Start + 3 * Period
    };

    [JsonIgnore] public bool Valid
    {
        get
        {
            static bool Value(double v) => Math.Abs(v) <= 1e12;
            static bool Time(double v) => v is >= 0 and <= 1e10;
            if (Type != VariationKind.Table)
                return Value(Low) && Time(Start) && Period is >= 1e-6 and <= 1e10 &&
                    (Type != VariationKind.Pulses || On > 0 && On < Period);
            return Points is { Length: > 0 and <= 10000 } && Points.All(r => r is { Length: 2 } && Time(r[0]) && Value(r[1])) &&
                Points.Zip(Points.Skip(1)).All(r => r.First[0] <= r.Second[0]) && (!Repeat || Points[^1][0] > 0);
        }
    }

    internal Variation Scaled(double factor) => factor == 1 ? this :
        this with { Low = Low * factor, Points = Points?.Select(r => new[] { r[0], r[1] * factor }).ToArray() };

    internal object Wire(double power) => Type == VariationKind.Table
        ? new { type = "table", points = Points, repeat = Repeat }
        : Type == VariationKind.Pulses ? new { type = "pulses", power, low = Low, period = Period, on = On, start = Start }
        : new { type = Type == VariationKind.Sine ? "sine" : "decay", power, low = Low, period = Period, start = Start };

    [DllImport("heat_solver_rs")][return: MarshalAs(UnmanagedType.I1)]
    static extern bool hs_profile(byte[] data, nuint length, double[] times, [Out] double[] values, nuint count);

    /// Evaluates the curve in the solver, so drawings show what it applies.
    public double[] Sample(double power, double[] times)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(Wire(power));
        var values = new double[times.Length];
        if (!hs_profile(data, (nuint)data.Length, times, values, (nuint)times.Length)) throw new InvalidDataException("variation");
        return values;
    }

    /// Reads a table from JSON ([[time, power], ...]) or from text with one row
    /// per line. Columns may be separated by tabs, semicolons, commas or spaces.
    public static double[][] Parse(string text,bool property=false)
    {
        double[][] rows;
        text = text.Trim().TrimStart('\uFEFF');
        if (text.StartsWith('[')) rows = JsonSerializer.Deserialize<double[][]>(text) ?? [];
        else
        {
            var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var list = new List<double[]>();
            for (int i = 0; i < lines.Length; i++)
            {
                // Spreadsheets with a decimal comma separate columns with ; or tabs.
                bool wide = lines[i].AsSpan().IndexOfAny(';', '\t') >= 0;
                var cells = lines[i].Split(wide ? [';', '\t'] : [',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var row = new double[2];
                bool ok = cells.Length == 2;
                for (int j = 0; j < 2 && ok; j++)
                    ok = double.TryParse(cells[j].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out row[j]);
                if (ok) list.Add(row);
                else if (i > 0 || lines[0].Any(char.IsDigit)) throw new InvalidDataException($"Line {i + 1}: {lines[i]}");
            }
            rows = list.ToArray();
        }
        if(property){
            if(rows.Length is 0 or >10000||rows.Any(r=>r is not {Length:2}||!(r[0]>=-273.15&&double.IsFinite(r[0])&&r[1]>0&&double.IsFinite(r[1])))||
                rows.Zip(rows.Skip(1)).Any(p=>p.First[0]>=p.Second[0]))
                throw new InvalidDataException("Enter increasing temperatures and positive property values.");
            return rows;
        }
        if (!new Variation(VariationKind.Table) { Points = rows }.Valid)
            throw new InvalidDataException("Enter one time and one power per row, with increasing times.");
        return rows;
    }
}

public partial record Plate
{
    /// Steady state cannot be reached while a source is still going to change.
    internal bool Settled(double time) => (Physics?.Tables().All(v=>time>=v.End)??true) && Sources.All(l => l.Variation == null || time >= l.Variation.End * (1 - 1e-9));
    internal const string EndlessRule = "A repeating heat source needs a final time. Set it in Settings → Time.";
    internal bool Endless => Options.FinalTime == 0 && (Sources.Any(l => l.Variation?.Periodic == true)||Physics?.Tables().Any(v=>v.Periodic)==true);
}
