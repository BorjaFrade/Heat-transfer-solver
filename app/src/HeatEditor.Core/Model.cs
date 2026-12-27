namespace HeatEditor.Core;

public enum Material { Steel, Copper, Aluminum, Void }
public enum Kind { Insulated, Temperature, Convection }
public readonly record struct Position(double X, double Y);
public record Shape(bool Circle, double X, double Y, double W, double H, Material Material)
{
    // W is the radius for circles. Rectangles start at their top-left corner.
    public bool Contains(double x, double y) => Circle
        ? (x - X) * (x - X) + (y - Y) * (y - Y) <= W * W
        : x >= X && x <= X + W && y >= Y && y <= Y + H;
}
public record Edge(Kind Type = Kind.Insulated, double Value = 20, double H = 50);
public record Plate(double Width, double Height, double Cell, Material Base, double Initial,
    Shape[] Shapes, Edge[] Edges, Position[] Probes)
{
    public int Nx => (int)Math.Round(Width / Cell);
    public int Ny => (int)Math.Round(Height / Cell);
    public int Index(Position p) => Math.Clamp((int)(p.X / Cell), 0, Nx - 1)
        + Nx * Math.Clamp((int)(p.Y / Cell), 0, Ny - 1);
    public int Hit(double x, double y) => Array.FindLastIndex(Shapes, s => s.Contains(x, y));
    public Material At(double x, double y) => Hit(x, y) is int i && i >= 0 ? Shapes[i].Material : Base;
}

// Edits use copy-on-write arrays. A complete pointer gesture commits one revision.
public class History(Plate initial)
{
    readonly Stack<Plate> past = new(), future = new();
    public Plate Current { get; private set; } = initial;
    public bool CanUndo => past.Count > 0;
    public bool CanRedo => future.Count > 0;
    public void Commit(Plate next)
    {
        past.Push(Current);
        future.Clear();
        Current = next;
    }
    public void Move(bool redo)
    {
        var from = redo ? future : past;
        if (!from.TryPop(out var next)) return;
        (redo ? past : future).Push(Current);
        Current = next;
    }
}
