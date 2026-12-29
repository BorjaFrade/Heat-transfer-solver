using System.Text.Json;
using System.Text.Json.Nodes;

namespace HeatEditor.Core;

// Wire types live here so changing the settings UI cannot silently change
// the case format. Playback speed belongs to the desktop preferences.
internal static class CaseSettings
{
    enum Mode { Automatic, Fixed }
    record Geometry(GeometryKind Type, double InnerRadius, double DepthMm, int Layers);
    record MeshInput(MeshLevel Level, double SpacingMm);
    record TimeInput(Mode Mode, Accuracy Accuracy, double Dt, Integrator Integrator,
        LinearMethod LinearSolver, double End, double SteadyRate);
    record View(bool Grid);
    record V3(Geometry Geometry, MeshInput Mesh, TimeInput Time, View View);

    public static JsonNode Write(Plate p)
    {
        var o = p.Options;
        var data = new V3(new(o.Geometry, o.InnerRadius, o.DepthMm, o.Layers), new(o.Level, p.Cell),
            new(o.Dt == 0 ? Mode.Automatic : Mode.Fixed, o.Accuracy, o.Dt, o.Dt == 0 ? Integrator.BDF2 : o.Scheme, o.Method, o.FinalTime, o.SteadyTolerance),
            new(o.Grid));
        return JsonSerializer.SerializeToNode(data, Settings.Json)!;
    }

    public static (Settings, double) Read(JsonNode node)
    {
        // Early v3 files had no explicit choice. Resolve it once on import.
        if (node["time"] is JsonObject timeNode &&
            string.Equals(timeNode["linear_solver"]?.ToString(), "Automatic", StringComparison.OrdinalIgnoreCase))
            timeNode["linear_solver"] = nameof(LinearMethod.Cholesky);
        var value = node.Deserialize<V3>(Settings.Json);
        if (value is not { Geometry: { } geometry, Mesh: { } mesh, Time: { } time, View: { } view })
            throw new InvalidDataException("settings");
        if (time.Mode == Mode.Fixed ? time.Dt <= 0 : time.Dt != 0 || time.Integrator != Integrator.BDF2)
            throw new InvalidDataException("settings.time");
        return (new Settings
        {
            Geometry = geometry.Type,
            InnerRadius = geometry.InnerRadius,
            DepthMm = geometry.DepthMm,
            Layers = geometry.Layers,
            Level = mesh.Level,
            Scheme = time.Integrator,
            Dt = time.Dt,
            Accuracy = time.Accuracy,
            Method = time.LinearSolver,
            FinalTime = time.End,
            SteadyTolerance = time.SteadyRate,
            Grid = view.Grid
        }, mesh.SpacingMm);
    }

    record V2(GeometryKind Geometry, string Scheme, string Method,
        double Dt = 0, double FinalTime = 0, double SteadyTolerance = .002,
        double Tolerance = 1e-9, int Iterations = 1000, int Layers = 5, double InnerRadius = 0, bool Grid = false);

    public static Settings Migrate(JsonNode node, out bool replacedIntegrator)
    {
        var old = node.Deserialize<V2>(Settings.Json) ?? throw new InvalidDataException("settings");
        if (string.IsNullOrWhiteSpace(old.Scheme) || string.IsNullOrWhiteSpace(old.Method))
            throw new InvalidDataException("settings");
        // Only v2 accepts unknown names. Version 3 validates both enums strictly.
        var scheme = old.Scheme.Trim().ToUpperInvariant();
        replacedIntegrator = scheme is not ("EXPLICIT" or "IMPLICIT");
        return new Settings
        {
            Geometry = old.Geometry,
            InnerRadius = old.InnerRadius,
            Layers = old.Layers,
            Grid = old.Grid,
            Dt = old.Dt,
            FinalTime = old.FinalTime,
            SteadyTolerance = old.SteadyTolerance,
            Scheme = old.Dt == 0 || replacedIntegrator ? Integrator.BDF2 :
                scheme == "EXPLICIT" ? Integrator.Explicit : Integrator.Implicit,
            Method = old.Method.Trim().ToUpperInvariant() switch
            {
                "CG" => LinearMethod.CG,
                "QR" => LinearMethod.QR,
                "LU" => LinearMethod.LU,
                _ => LinearMethod.Cholesky
            }
        };
    }
}
