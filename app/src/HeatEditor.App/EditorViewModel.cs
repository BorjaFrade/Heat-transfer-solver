using CommunityToolkit.Mvvm.ComponentModel;

namespace HeatEditor.App;

public partial class EditorViewModel : ObservableObject
{
    public static Plate Example(string id) => CaseFile.Read(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "examples", id + ".json")));
    public History History { get; private set; } = new(Example("hole"));
    public Plate Model => History.Current;
    // Negative selections denote the plate (-1), edges (-2 .. -7) and points (-8 and below).
    public bool PlacingPoint { get; private set; }
    public int PointIndex => -8 - Selection;
    public void BeginPoint()
    {
        CancelDrawing(); PlacingProbe = false; PlacingPoint = !PlacingPoint;
        if (PlacingPoint) Pause();
        Changed?.Invoke();
    }
    public bool PlacePoint(Position pos)
    {
        if (!Model.Solid(pos)) return false;
        int cell = Model.Index(pos);
        int existing = Array.FindIndex(Model.Points, pt => Model.OneDimensional ? Model.Index(pt.Position) == cell : pt.Position == pos);
        if (existing >= 0) Select(-8 - existing);
        else
        {
            var point = new FixedPoint(Model.OneDimensional ? Model.Center(cell) : pos, 100);
            Edit(Model with { Points = [.. Model.Points, point] }, -8 - Model.Points.Length);
        }
        return true;
    }
    public void RemovePoint() => Edit(Model with { Points = Model.Points.Where((_, i) => i != PointIndex).ToArray() });
    [ObservableProperty] private int selection = 1;
    [ObservableProperty] private bool thermal = true;
    [ObservableProperty] private bool contours = true;
    public event Action? Changed;
    public void Load(Plate p) { History = new History(p); Reset(); Select(p.Shapes.Length - 1); }
    public void Select(int index) { Sides.Clear(); CancelDrawing(); PlacingProbe = false; PlacingPoint = false; Selection = index; Changed?.Invoke(); }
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
    public void Mode(bool thermal) { if (!thermal) { PlacingProbe = false; Pause(); } Thermal = thermal; Changed?.Invoke(); }
}
