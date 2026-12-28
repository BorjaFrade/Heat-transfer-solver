using Avalonia.Layout;
using System.Globalization;

namespace HeatEditor.App;

public partial class EditorWindow
{
    string SliceLabel(Plate p) => p.Nz > 1 ? $"z = {vm.SliceZ:G5} mm" : "";
}
