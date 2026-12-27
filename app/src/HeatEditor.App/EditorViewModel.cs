using CommunityToolkit.Mvvm.ComponentModel;

namespace HeatEditor.App;

public partial class EditorViewModel : ObservableObject
{
    public static Plate Example(string id) => CaseFile.Read(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "examples", id + ".json")));
    public History History { get; private set; } = new(Example("hole"));
    public Plate Model => History.Current;
    // Negative selections denote the base plate (-1) and the four edges (-2 .. -5).
    [ObservableProperty] private int selection = 1;
    [ObservableProperty] private bool thermal = true;
    [ObservableProperty] private bool contours = true;
    public event Action? Changed;
    public void Load(Plate p) { Reset(); History = new History(p); Select(p.Shapes.Length - 1); }
    public void Select(int index) { Selection = index; Changed?.Invoke(); }
    public void Edit(Plate p, int index = -1)
    {
        History.Commit(p);
        Reset();
        Select(index);
    }
    public void Undo(bool redo)
    {
        if (redo ? !History.CanRedo : !History.CanUndo) return;
        History.Move(redo);
        Reset(); Select(-1);
    }
    public void Mode(bool thermal) { if (!thermal) Pause(); Thermal = thermal; Changed?.Invoke(); }
}
