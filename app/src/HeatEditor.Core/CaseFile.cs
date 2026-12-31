using System.Text.Json;
using System.Text.Json.Nodes;

namespace HeatEditor.Core;

public static class CaseFile
{
    static readonly string[] Names = ["left", "right", "top", "bottom", "front", "back"];
    static string Key(object value) => (value is Material m?MaterialKey.Name(m):value.ToString()!).ToLowerInvariant();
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
        try
        {
            var m=MaterialKey.Parse(key);
            if (Key(m)==key && (allowVoid || m!=Material.Void)) return m;
        }
        catch(JsonException) { }
        throw new InvalidDataException(path + "material");
    }
    public static Plate Read(string json) => Read(json, out _);
    public static Plate Read(string json, out bool replacedIntegrator, CancellationToken token=default) {
        var p=Parse(json,out replacedIntegrator,token).Rounded();
        p.Physics?.Validate(p);
        return p;
    }
    static Plate Parse(string json, out bool replacedIntegrator, CancellationToken token)
    {
        var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) ?? throw new InvalidDataException("JSON");
        if (root["cells"] != null && root["lengths_m"] != null)
            throw new InvalidDataException("Legacy console case. Use examples/bar.json, plate.json or block.json as a template. Convert metres to mm, set end = dt × steps and map faces_c to left, right, top, bottom, front and back.");
        var version = Num(Get(root, "version"), "version", 1, 9);
        if (version == 5 && root["bar_area_mm2"] == null) throw new InvalidDataException("version 5 requires bar_area_mm2");
        if (version != Math.Truncate(version)) throw new InvalidDataException("version");
        var d = Get(root, "domain");
        var (w, h, _) = Pair(Get(d, "size_mm", "domain."), "domain.size_mm", version>=8?.01:1, 10000, 10000);
        replacedIntegrator = false;
        Settings options;
        double cell;
        if (version >= 3) (options, cell) = CaseSettings.Read(Get(root, "settings"));
        else
        {
            options = version == 1 ? new Settings() : CaseSettings.Migrate(Get(root, "settings"), out replacedIntegrator);
            cell = Num(Get(d, "cell_mm", "domain."), "domain.cell_mm", .01, Math.Min(w, h));
        }
        var initial = Num(Get(root, "initial_temperature"), "initial_temperature", -200, 2000);
        if (Get(root, "shapes") is not JsonArray list || list.Count > 256) throw new InvalidDataException("shapes");
        var shapes = list.Select((s, i) =>
        {
            string p = $"shapes[{i}].";
            if (s == null) throw new InvalidDataException(p);
            var m = ReadMaterial(s, p, true);
            if (version >= 4 && s["contour"] != null)
            {
                var shape = DecodeContour(s["contour"]!, p);
                return shape with { Material = m };
            }
            switch (Word(Get(s, "type", p), p + "type"))
            {
                case "circle":
                    var c = Pair(Get(s, "center", p), p + "center", 0, 10000, 10000);
                    var circle = new Shape(true, c.X, c.Y, Num(Get(s, "radius", p), p + "radius", version >= 4 ? .0001 : 1, 10000), 0, m);
                    if (!Mesh.Intersects(circle, w, h)) throw new InvalidDataException(p + "center");
                    return circle;
                case "rect":
                    var a = Pair(Get(s, "origin", p), p + "origin", 0, w, h);
                    var b = Pair(Get(s, "size", p), p + "size", 1, 10000, 10000);
                    if (a.X >= w || a.Y >= h) throw new InvalidDataException(p + "origin");
                    return new Shape(false, a.X, a.Y, b.X, b.Y, m);
                default: throw new InvalidDataException(p + "type");
            }
        }).ToArray();
        var bc = Get(root, "boundaries");
        var edges = Names.Select(name =>
        {
            if (version == 1 && name is "front" or "back") return new Edge();
            var n = Get(bc, name, "boundaries.");
            string p = "boundaries." + name + ".";
            double T(string key) => Num(Get(n, key, p), p + key, -200, 2000);
            var edge = Word(Get(n, "type", p), p + "type") switch
            {
                "temperature" => new Edge(Kind.Temperature, T("value")),
                "convection" => new Edge(Kind.Convection, T("ambient"), Num(Get(n, "h", p), p + "h", 1, 100000)),
                "insulated" => new Edge(),
                _ => throw new InvalidDataException(p + "type")
            };
            return version >= 4 && n["heat"] != null ? edge with { Heat = Num(n["heat"], p + "heat", -1e12, 1e12), Total = n["total"]?.GetValue<bool>() ?? false } : edge;
        }).ToArray();
        Position Location(JsonNode node, string path)
        {
            if (node is JsonArray a && a.Count == 3 && options.Geometry == GeometryKind.Block)
                return new(Num(a[0], path, 0, w), Num(a[1], path, 0, h), Num(a[2], path, 0, options.DepthMm > 0 ? options.DepthMm : cell * options.Layers));
            return Pair(node, path, 0, w, h);
        }
        var data = Get(root, "probes");
        string[] labels = ["A", "B"], colors = ["#B02A5F", "#3986AB"];
        Position[] probes;
        if (version == 1) probes = labels.Select(k => Pair(Get(data, k, "probes."), "probes." + k, 0, w, h)).ToArray();
        else
        {
            if (data is not JsonArray items || items.Count > 12) throw new InvalidDataException("probes");
            labels = new string[items.Count]; colors = new string[items.Count]; probes = new Position[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                string path = $"probes[{i}].";
                var item = items[i] ?? throw new InvalidDataException(path);
                labels[i] = Word(Get(item, "name", path), path + "name").Trim();
                colors[i] = Word(Get(item, "color", path), path + "color");
                if (labels[i].Length is < 1 or > 12 || labels[i].Any(char.IsControl) ||
                    labels.Take(i).Contains(labels[i], StringComparer.OrdinalIgnoreCase)) throw new InvalidDataException(path + "name");
                if (!System.Text.RegularExpressions.Regex.IsMatch(colors[i], @"^#[0-9a-fA-F]{6}\z")) throw new InvalidDataException(path + "color");
                probes[i] = Location(Get(item, "position", path), path + "position");
            }
        }
        var material = ReadMaterial(d, "domain.", false);
        CustomMaterial? custom = null;
        if (root.AsObject().ContainsKey("custom_material"))
        {
            var node = Get(root, "custom_material");
            const string prefix = "custom_material.";
            var name = Word(Get(node, "name", prefix), prefix + "name").Trim();
            if (!CustomMaterial.ValidName(name)) throw new InvalidDataException(prefix + "name");
            double Property(string key) => Num(Get(node, key, prefix), prefix + key, CustomMaterial.Min, CustomMaterial.Max);
            custom = new(name, Property("conductivity"), Property("density"), Property("specific_heat"));
        }
        if (custom == null && (material == Material.Custom || shapes.Any(s => s.Material == Material.Custom)))
            throw new InvalidDataException("custom_material");
        var plate = new Plate(w, h, cell, material, initial, shapes, edges, probes)
        {
            BarAreaMm2 = version >= 5 && root["bar_area_mm2"]!=null ? Num(root["bar_area_mm2"], "bar_area_mm2", .000001, 1e8) : null,
            Embedded = version>=7,
            Custom = custom,
            Options = options,
            ProbeNames = labels,
            ProbeColors = colors
        };
        if (version >= 4)
        {
            var drawing = Get(root, "drawing").Deserialize<Drawing>(Settings.Json) ?? throw new InvalidDataException("drawing");
            if (drawing.Outline != null) ValidateContour(drawing.Outline, "outline");
            if (drawing.Sources == null || drawing.Sources.Length > 4096 || drawing.ThicknessMm is < .001 or > 10000 || drawing.SnapMm is < 0 or > 10000 ||
                drawing.Refinement is not { Growth: > 0 and <= 2, Segments: >= 8 and <= 4096, Across: >= 1 and <= 100 }) throw new InvalidDataException("drawing");
            foreach (var l in drawing.Sources)
            {
                if (l == null || Math.Abs(l.Power) > 1e12 || l.Region is int r && (r < -1 || r >= shapes.Length || l.A != null || l.B != null) ||
                    l.Region == null && (l.A == null || l.A == l.B || l.B == null && !l.Total) || l.From < 0 || l.To <= l.From ||
                    l.Variation is { Valid: false })
                    throw new InvalidDataException("sources");
            }
            plate = plate with
            {
                Outline = drawing.Outline,
                Thickness = drawing.ThicknessMm,
                Refinement = drawing.Refinement,
                Snap = drawing.SnapMm,
                PerMetre = drawing.PerMetre,
                Sources = drawing.Sources
            };
        }
        if(version==8 || version==9 && root["solid"]!=null)
        {
            var archive=Get(root,"solid").Deserialize<SolidArchive>(Settings.Json)??throw new InvalidDataException("solid");
            plate=plate with {Imported=SolidImport.Restore(archive,plate,token,version==9)};
        }
        if (version>=7)
        {
            var specs=Get(root,"materials").Deserialize<Dictionary<string,MaterialSpec>>(Settings.Json);
            if (specs==null || specs.Count>4100 || specs.Values.Any(x=>x==null)) throw new InvalidDataException("materials");
            foreach(var value in specs.Values) value.Validate();
            var extra=new List<MaterialSpec>();
            while(specs.TryGetValue("slot"+(5+extra.Count),out var next)) extra.Add(next);
            plate=plate with {Extra=extra.ToArray()};
            var expected=Snapshot(plate);
            if(extra.Count>4096 || specs.Count!=expected.Count || expected.Any(e=>!specs.TryGetValue(e.Key,out var v) ||
                (v.Conductivity,v.Density,v.SpecificHeat)!=(e.Value.Conductivity,e.Value.Density,e.Value.SpecificHeat)))
                throw new InvalidDataException("materials");
        }
        foreach(var m in plate.Used) _=plate.Spec(m);
        if(version==9) plate=plate with {Physics=Get(root,"physics").Deserialize<ThermalPhysics>(Settings.Json)??throw new InvalidDataException("physics")};
        options.Validate(plate);
        if (!root.AsObject().ContainsKey("fixed_points")) return plate;
        if (root["fixed_points"] is not JsonArray points || points.Count > plate.Count)
            throw new InvalidDataException("fixed_points");
        var occupied = new HashSet<int>();
        return plate with
        {
            Points = points.Select((point, index) =>
        {
            string path = $"fixed_points[{index}].";
            if (point == null) throw new InvalidDataException(path);
            var pos = Location(Get(point, "position", path), path + "position");
            if (!occupied.Add(plate.Index(pos))) throw new InvalidDataException(path + "position");
            return new FixedPoint(version >= 4 && !plate.OneDimensional ? pos : plate.Center(plate.Index(pos)),
                Num(Get(point, "temperature", path), path + "temperature", -200, 2000));
        }).ToArray()
        };
    }

    record Drawing(Shape? Outline, double ThicknessMm, Refinement Refinement, double SnapMm, bool PerMetre, Source[] Sources);
    static void ValidateContour(Shape shape, string name)
    {
        if (shape.W <= 0 || shape.W > 10000 || !shape.Circle && shape.H <= 0 || shape.Spacing <= 0 ||
            shape.Path is { Length: 0 or > 10000 }) throw new InvalidDataException(name);
        if (shape.Path is not { } path) return;
        if (shape.Circle && path.Length != 1 || !shape.Circle && path.Length < 2 || path.Any(s => s == null) ||
            path.Select(s => s.Id).Distinct().Count() != path.Length) throw new InvalidDataException(name + ".sides");
        foreach (var side in path)
        {
            if (side.Parts is not { Length: > 0 and <= 4096 } || side.Parts.Any(part => part?.Condition == null) ||
                side.Parts[0].Start != 0 || side.Spacing <= 0 || Math.Abs(side.Sweep) > 360)
                throw new InvalidDataException(name + ".parts");
            double previous = -1;
            foreach (var part in side.Parts)
            {
                if (part.Start <= previous || part.Start >= 1 || part.Condition.H < 0) throw new InvalidDataException(name + ".portion");
                previous = part.Start;
            }
        }
    }
    static Shape DecodeContour(JsonNode node, string name)
    {
        var s = node.Deserialize<Shape>(Settings.Json) ?? throw new InvalidDataException(name);
        ValidateContour(s, name); return s;
    }
    static object Encode(Shape s) => s.FromZ != null || s.ToZ != null || s.Path != null || s.Spacing != null || s.FixedTemperature != null
        ? new { type = s.Circle ? "circle" : "contour", material = Key(s.Material), contour = JsonSerializer.SerializeToNode(s, Settings.Json) }
        : s.Circle
        ? new { type = "circle", center = new[] { s.X, s.Y }, radius = s.W, material = Key(s.Material) }
        : new { type = "rect", origin = new[] { s.X, s.Y }, size = new[] { s.W, s.H }, material = Key(s.Material) };
    static object Encode(Edge e) => e.Type switch
    {
        Kind.Temperature => new { type = "temperature", value = e.Value },
        Kind.Convection => new { type = "convection", h = e.H, ambient = e.Value, heat = e.Heat, total = e.Total },
        _ => new { type = "insulated", heat = e.Heat, total = e.Total }
    };
    static Dictionary<string,MaterialSpec> Snapshot(Plate p) =>
        p.Used.Concat(Enumerable.Range(5,p.Extra.Length).Select(i=>(Material)i)).Distinct().ToDictionary(m=>Key(m),p.Spec);
    public static string Write(Plate p) => JsonSerializer.Serialize(new
    {
        physics=p.Physics==null?null:JsonSerializer.SerializeToNode(p.Physics,Settings.Json),
        materials = p.Physics!=null || p.Embedded || p.Extra.Length>0 ? JsonSerializer.SerializeToNode(Snapshot(p),Settings.Json) : null,
        solid = p.Imported==null?null:JsonSerializer.SerializeToNode(p.Imported.File,Settings.Json),
        version = p.Physics!=null?9:p.Imported!=null?8:p.Embedded || p.Extra.Length>0 ? 7 : p.Shapes.Append(p.Outline).Any(s=>s?.FromZ!=null || s?.ToZ!=null || s?.Path?.Any(e=>e.Group!=null)==true) ? 6 : p.BarAreaMm2.HasValue ? 5 : 4,
        bar_area_mm2 = p.BarAreaMm2,
        drawing = JsonSerializer.SerializeToNode(new Drawing(p.Outline, p.Thickness, p.Refinement, p.Snap, p.PerMetre, p.Sources), Settings.Json),
        settings = CaseSettings.Write(p),
        custom_material = p.Custom,
        fixed_points = p.Points.Length == 0 ? null : p.Points.Select(point => new
        {
            position = Coordinates(p, point.Position),
            temperature = point.Temperature
        }),
        domain = new { size_mm = new[] { p.Width, p.Height }, material = Key(p.Base) },
        initial_temperature = p.Initial,
        shapes = p.Shapes.Select(Encode),
        boundaries = Names.Select((name, i) => (name, edge: Encode(p.Edges.ElementAtOrDefault(i) ?? new Edge()))).ToDictionary(x => x.name, x => x.edge),
        probes = p.Probes.Select((q, i) => new { name = p.ProbeNames[i], color = p.ProbeColors[i], position = Coordinates(p, q) })
    }, new JsonSerializerOptions
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    });
    static double[] Coordinates(Plate p, Position q) => p.Options.Geometry == GeometryKind.Block ? [q.X, q.Y, q.Z] : [q.X, q.Y];
}
