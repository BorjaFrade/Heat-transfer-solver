using System.Text.Json;
using System.Text.Json.Nodes;

namespace HeatEditor.Core;

public static class CaseFile
{
    static readonly string[] Names = ["left", "right", "top", "bottom"];
    static string Key(object value) => value.ToString()!.ToLowerInvariant();
    static JsonNode Get(JsonNode n, string key, string path = "") =>
        n is JsonObject && n[key] is { } child ? child : throw new InvalidDataException(path + key);
    static string Word(JsonNode n, string path) => n is JsonValue v && v.TryGetValue<string>(out var s)
        ? s : throw new InvalidDataException(path);
    static double Num(JsonNode? n, string path, double min, double max) =>
        n is JsonValue v && v.TryGetValue<double>(out var d) && d >= min && d <= max ? d :
        throw new InvalidDataException($"{path} [{min}, {max}]");
    static Position Pair(JsonNode n, string path, double min, double x, double y)
    {
        if (n is not JsonArray a || a.Count != 2) throw new InvalidDataException(path);
        return new(Num(a[0], path + "[0]", min, x), Num(a[1], path + "[1]", min, y));
    }
    static Material ReadMaterial(JsonNode n, string path, bool allowVoid)
    {
        var key = Word(Get(n, "material", path), path + "material");
        foreach (var m in Enum.GetValues<Material>())
            if (Key(m) == key && (allowVoid || m != Material.Void)) return m;
        throw new InvalidDataException(path + "material");
    }
    public static Plate Read(string json)
    {
        var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) ?? throw new InvalidDataException("JSON");
        Num(Get(root, "version"), "version", 1, 1);
        var d = Get(root, "domain");
        var (w, h) = Pair(Get(d, "size_mm", "domain."), "domain.size_mm", 1, 10000, 10000);
        double cell = Num(Get(d, "cell_mm", "domain."), "domain.cell_mm", 0.01, Math.Min(w, h));
        if (new[] { w / cell, h / cell }.Any(x => Math.Abs(x - Math.Round(x)) > 1e-8) || w * h / (cell * cell) > 250000.00001)
            throw new InvalidDataException("domain.size_mm / domain.cell_mm");
        var initial = Num(Get(root, "initial_temperature"), "initial_temperature", -200, 2000);
        if (Get(root, "shapes") is not JsonArray list || list.Count > 256) throw new InvalidDataException("shapes");
        var shapes = list.Select((s, i) =>
        {
            string p = $"shapes[{i}].";
            if (s == null) throw new InvalidDataException(p);
            var m = ReadMaterial(s, p, true);
            switch (Word(Get(s, "type", p), p + "type"))
            {
                case "circle":
                    var c = Pair(Get(s, "center", p), p + "center", 0, w, h);
                    return new Shape(true, c.X, c.Y, Num(Get(s, "radius", p), p + "radius", 1, Math.Min(w, h)), 0, m);
                case "rect":
                    var a = Pair(Get(s, "origin", p), p + "origin", 0, w, h);
                    var b = Pair(Get(s, "size", p), p + "size", 1, w, h);
                    if (a.X >= w || a.Y >= h) throw new InvalidDataException(p + "origin");
                    return new Shape(false, a.X, a.Y, b.X, b.Y, m);
                default: throw new InvalidDataException(p + "type");
            }
        }).ToArray();
        var bc = Get(root, "boundaries");
        var edges = Names.Select(name =>
        {
            var n = Get(bc, name, "boundaries.");
            string p = "boundaries." + name + ".";
            double T(string key) => Num(Get(n, key, p), p + key, -200, 2000);
            return Word(Get(n, "type", p), p + "type") switch
            {
                "temperature" => new Edge(Kind.Temperature, T("value")),
                "convection" => new Edge(Kind.Convection, T("ambient"), Num(Get(n, "h", p), p + "h", 1, 100000)),
                "insulated" => new Edge(),
                _ => throw new InvalidDataException(p + "type")
            };
        }).ToArray();
        var probes = new[] { "A", "B" }.Select(k => Pair(Get(Get(root, "probes"), k, "probes."), "probes." + k, 0, w, h)).ToArray();
        return new(w, h, cell, ReadMaterial(d, "domain.", false), initial, shapes, edges, probes);
    }

    static object Encode(Shape s) => s.Circle
        ? new { type = "circle", center = new[] { s.X, s.Y }, radius = s.W, material = Key(s.Material) }
        : new { type = "rect", origin = new[] { s.X, s.Y }, size = new[] { s.W, s.H }, material = Key(s.Material) };
    static object Encode(Edge e) => e.Type switch
    {
        Kind.Temperature => new { type = "temperature", value = e.Value },
        Kind.Convection => new { type = "convection", h = e.H, ambient = e.Value },
        _ => new { type = "insulated" }
    };
    public static string Write(Plate p) => JsonSerializer.Serialize(new
    {
        version = 1,
        domain = new { size_mm = new[] { p.Width, p.Height }, cell_mm = p.Cell, material = Key(p.Base) },
        initial_temperature = p.Initial,
        shapes = p.Shapes.Select(Encode),
        boundaries = Names.Zip(p.Edges.Select(Encode)).ToDictionary(),
        probes = new { A = new[] { p.Probes[0].X, p.Probes[0].Y }, B = new[] { p.Probes[1].X, p.Probes[1].Y } }
    }, new JsonSerializerOptions { WriteIndented = true });
}
