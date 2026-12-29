using System.Text.Json.Serialization;

namespace HeatEditor.Core;

public sealed record CustomMaterial(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("conductivity")] double Conductivity,
    [property: JsonPropertyName("density")] double Density,
    [property: JsonPropertyName("specific_heat")] double SpecificHeat)
{
    [JsonIgnore] public double VolumetricCapacity => Density * SpecificHeat;
    public const double Min = 0.000001;
    public const double Max = 1000000;
    public static bool ValidName(string name) => name.Trim().Length is > 0 and <= 24
        && !name.Any(char.IsControl) && !Enum.GetNames<Material>().Contains(name.Trim(), StringComparer.OrdinalIgnoreCase);
}
