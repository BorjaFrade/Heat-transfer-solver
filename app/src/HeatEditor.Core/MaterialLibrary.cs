using System.Text.Json;
using System.Text.Json.Serialization;

namespace HeatEditor.Core;

public sealed record MaterialSpec(string Name,double Conductivity,double Density,double SpecificHeat,
    string Color,double ReferenceC,string Source)
{
    public void Validate()
    {
        static bool Property(double v)=>v is >=CustomMaterial.Min and <=CustomMaterial.Max;
        if (string.IsNullOrWhiteSpace(Name) || Name.Length>64 || Name.Any(char.IsControl) ||
            !Property(Conductivity) || !Property(Density) || !Property(SpecificHeat) ||
            Color is not {Length:7} || Color[0]!='#' || !Color.Skip(1).All(Uri.IsHexDigit) ||
            ReferenceC is not (>=-273.15 and <=10000) || string.IsNullOrWhiteSpace(Source) || Source.Length>2048)
            throw new InvalidDataException("Invalid material properties.");
    }
}

public static class MaterialLibrary
{
    const string A="Incropera et al., Fundamentals of Heat and Mass Transfer, 6th ed., Table A.";
    const string Legacy="HeatSim v4 k and volumetric capacity. Effective cp = capacity / density. Density from "+A+"1, ";
    const string Make="https://www.makeitfrom.com/material-properties/";
    const string Board="COMSOL Circuit Board, Table 1, https://cds.comsol.com/model/download/35640/circuit_board.pdf";
    // 300 K corresponds to 26.85 °C. For constant model data without a stated
    // test temperature, 20 °C is a nominal reference, not a measurement.
    public static readonly IReadOnlyList<MaterialSpec> Defaults=Array.AsReadOnly<MaterialSpec>([
        new("Steel",45,7854,3750000d/7854,"#A9A6B0",26.85,Legacy+"plain carbon steel"),
        new("Copper",400,8933,3450000d/8933,"#E39A72",26.85,Legacy+"pure copper"),
        new("Aluminum",205,2702,2420000d/2702,"#DFE1E8",26.85,Legacy+"pure aluminum"),
        new("Carbon steel, plain",60.5,7854,434,"#8992A1",26.85,A+"1"),
        new("Stainless steel AISI 302",15.1,8060,480,"#B7C7D1",26.85,"Moran et al., Engineering Thermodynamics, 9th ed., Table A-19"),
        new("Aluminum 2024-T6",177,2770,875,"#BECAD9",26.85,A+"1"),
        new("Aluminum, pure",237,2702,903,"#D4DEE3",26.85,A+"1"),
        new("Copper, pure",401,8933,385,"#CD7645",26.85,A+"1"),
        new("Cartridge brass",110,8530,380,"#E2BD68",26.85,A+"1"),
        new("Phosphor bronze",54,8780,355,"#BC8556",26.85,A+"1"),
        new("Gray cast iron",46,7500,490,"#717680",20,Make+"Grey-Cast-Iron"),
        new("Titanium B817 I Gr 2 A",7.1,4400,560,"#9DA4CA",20,Make+"ASTM-B817-Type-I-Grade-2-Class-A-Titanium"),
        new("Glass, soda lime",1.4,2500,750,"#A3DACC",26.85,A+"3"),
        new("Glass, Pyrex",1.4,2225,835,"#A0CCD9",26.85,A+"3"),
        new("Concrete, stone mix",1.4,2300,880,"#B8B4AC",26.85,"Moran et al., Engineering Thermodynamics, 9th ed., Table A-19"),
        new("Softwood, fir or pine",.12,510,1380,"#E7BF8E",26.85,A+"3"),
        new("Hardwood, oak or maple",.16,720,1255,"#CB9465",26.85,A+"3"),
        new("Cork",.039,120,1800,"#AD7852",26.85,A+"3"),
        new("Expanded polystyrene",.040,16,1210,"#DAD8C8",26.85,A+"3, molded beads"),
        new("Glass fiber insulation",.036,105,795,"#ECCE7F",26.85,A+"3, organic bonded"),
        new("ABS, unfilled",.23,1100,1400,"#B599C1",20,Make+"Unfilled-ABS"),
        new("Polycarbonate, unfilled",.2,1200,1200,"#8DC2D3",20,Make+"Unfilled-PC"),
        new("FR-4",.30,1900,1369,"#55AA83",20,Board),
        new("Silicon",163,2330,703,"#817790",20,Board),
        new("Thermal grease",1,2000,1500,"#97B4BF",20,"Energies 13 (2020) 557, section 3 example, k = 1 variant. https://doi.org/10.3390/en13030557")
    ]);
    public static string PathName=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HeatEditor","materials.json");
    static readonly JsonSerializerOptions Format=new(Settings.Json){WriteIndented=true};
    public static MaterialSpec[] Parse(string json)
    {
        var items=JsonSerializer.Deserialize<MaterialSpec[]>(json,Format);
        if (items==null || items.Length>4096 || items.Any(x=>x==null)) throw new InvalidDataException("materials");
        foreach(var item in items) item.Validate();
        return items;
    }
    public static string Export(IEnumerable<MaterialSpec> values)
    {
        var json=JsonSerializer.Serialize(values,Format);
        Parse(json);
        return json;
    }
    public static MaterialSpec[] Load(string path)=>File.Exists(path)?Parse(File.ReadAllText(path)):Defaults.ToArray();
    public static void Save(string path,IEnumerable<MaterialSpec> items)
    {
        var json=Export(items);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temporary=path+"."+Guid.NewGuid()+".tmp";
        try { File.WriteAllText(temporary,json); File.Move(temporary,path,true); }
        finally { File.Delete(temporary); }
    }
}

// The first five slots keep the historical ABI. Further indices are local
// to this case and never refer to a position in the user's library.
public partial record Plate
{
    public bool Embedded {get;init;}=true;
    public MaterialSpec[] Extra {get;init;}=[];
    public IEnumerable<Material> Materials=>Enumerable.Range(0,5+Extra.Length)
        .Select(i=>(Material)i).Where(m=>m!=Material.Void && (m!=Material.Custom || Custom!=null));
    public IEnumerable<Material> Used=>Shapes.Select(s=>s.Material).Concat(Imported?.File.Bodies??[]).Prepend(Base).Where(m=>m!=Material.Void).Distinct();
    public MaterialSpec Spec(Material m)=>m switch
    {
        Material.Steel or Material.Copper or Material.Aluminum=>MaterialLibrary.Defaults[(int)m],
        Material.Custom when Custom!=null=>new(Custom.Name,Custom.Conductivity,Custom.Density,Custom.SpecificHeat,
            "#87C8BE",20,"User-defined HeatSim custom material, nominal reference"),
        _ when (int)m>=5 && (int)m<5+Extra.Length=>Extra[(int)m-5],
        _=>throw new InvalidDataException("material")
    };
    public double Conductivity(Material m)=>(int)m<5?Solver.K(m,Custom):Spec(m).Conductivity;
    public double Capacity(Material m)=>(int)m<5?Solver.Capacity(m,Custom):Spec(m).Density*Spec(m).SpecificHeat;
    public Plate RemoveMaterial(Material id)
    {
        if((int)id<5 || (int)id>=5+Extra.Length || Used.Contains(id)) throw new InvalidOperationException("Material is reserved or in use.");
        Material Remap(Material m)=>(int)m>(int)id?m-1:m;
        return this with {Physics=WithoutMaterial((int)id),Extra=Extra.Where((_,i)=>i+5!=(int)id).ToArray(),Base=Remap(Base),
            Imported=Imported is {} solid?solid with {File=solid.File with {Bodies=solid.File.Bodies.Select(Remap).ToArray()}}:null,
            Outline=Outline is {} outline?outline with {Material=Remap(Base)}:null,
            Shapes=Shapes.Select(s=>s with {Material=Remap(s.Material)}).ToArray()};
    }
    public Plate Include(MaterialSpec spec,out Material id)
    {
        spec.Validate();
        foreach(var m in Materials) if(Spec(m)==spec) { id=m; return this; }
        if (Extra.Length>=4096) throw new InvalidDataException("materials");
        id=(Material)(5+Extra.Length);
        return this with {Extra=[..Extra,spec], Embedded=true};
    }
}

sealed class MaterialKey : JsonConverter<Material>
{
    public static string Name(Material m)=>(int)m>=5?"slot"+(int)m:m.ToString();
    public static Material Parse(string? key)
    {
        foreach(var m in Enum.GetValues<Material>()) if(string.Equals(m.ToString(),key,StringComparison.OrdinalIgnoreCase)) return m;
        if(key?.StartsWith("slot",StringComparison.Ordinal)==true && int.TryParse(key[4..],out int i) && i is >=5 and <4101 && key=="slot"+i) return (Material)i;
        throw new JsonException("material");
    }
    public override Material Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)=>Parse(reader.GetString());
    public override void Write(Utf8JsonWriter writer,Material value,JsonSerializerOptions options)=>writer.WriteStringValue(Name(value));
}
