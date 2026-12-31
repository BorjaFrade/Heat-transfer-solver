using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.Controls.Primitives;
using ScottPlot.Avalonia;

namespace HeatEditor.App;

public partial class EditorWindow : Window
{
    readonly EditorViewModel vm = new();
    readonly Avalonia.Media.Imaging.Bitmap logo;
    TextBlock appName = null!;
    Button stop = null!;
    readonly ContentControl stage = new(), inspector = new(), footer = new(), header = new();
    readonly string[] presets = ["hole", "sink", "bridge", "bracket", "heater", "chip"];
    readonly string[] round = ["rod", "heated-rod", "pipe", "insulated-pipe", "ball", "hollow-sphere"];
    readonly string[] variable = ["pebble", "fuel-rod", "processor"];
    readonly string[] physical = ["radiative-plate", "thermal-cycle"];
    readonly string[] edges = ["left", "right", "top", "bottom", "front", "back"];
    public EditorWindow()
    {
        DataContext = vm;
        ConnectFiles();
        scrub.Seek = Seek; scrub.Neighbour = vm.Neighbour;
        Opened += Review;
        Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri(Assets + "HeatSim.ico")));
        using var image = Avalonia.Platform.AssetLoader.Open(new Uri(Assets + "HeatSim.png"));
        logo = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(image, 96);
        Title = L("title"); Width = 1360; Height = 860; MinWidth = 1000; MinHeight = 640;
        FontFamily = new(Assets + "#Onest");
        FontSize = 14;
        var grid = new Grid { Margin = new(12), ColumnDefinitions = new("*,292"), RowDefinitions = new("46,*,132"), RowSpacing = 12, ColumnSpacing = 12 };
        Place(grid, header, 0, 0, 2); Place(grid, stage, 0, 1); Place(grid, inspector, 1, 1); Place(grid, footer, 0, 2, 2);
        foreach (var host in new[] { header, stage, inspector, footer })
        {
            host.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            host.VerticalContentAlignment = VerticalAlignment.Stretch;
        }
        Content = new Border { Child = grid };
        vm.Changed += Refresh;
        SizeChanged += (_, _) => appName.IsVisible = Bounds.Width >= 1230;
        timer.Tick += (_, _) => { if (vm.Poll()) UpdateFrame(); else if (vm.Direct && vm.Running) status.Text = vm.Stage < 2 ? L("wait") : string.Format(L("solving"), vm.Stage - 2); }; timer.Start();
        Closed += (_, _) => { recording?.Cancel(); timer.Stop(); vm.Reset(); logo.Dispose(); };
        ActualThemeVariantChanged += (_, _) => { if (recording == null) Refresh(); };
        Refresh();
        vm.InvalidateGrid();
    }

    void Refresh()
    {
        Dark = ActualThemeVariant == ThemeVariant.Dark;
        Background = Bg; Foreground = Fg; ((Border)Content!).Background = Bg;
        var top = new Grid { ColumnDefinitions = new("Auto,*,Auto") };
        var left = Row(3);
        appName = Label(Title!, 17, true);
        appName.IsVisible = Bounds.Width >= 1230;
        left.Children.Add(new Image { Source = logo, Width = 32, Height = 32, VerticalAlignment = VerticalAlignment.Center });
        left.Children.Add(appName);
        var examples = Btn(L("examples"), () => { }, L("examples") + "  ▾");
        examples.Background = PanelColor;
        var menu = new MenuFlyout();
        AddExamples(menu.Items);
        examples.Flyout = menu;
        left.Children.Add(examples);
        foreach (var (key, icon) in new[]
        {
            ("new", "M4,2 H14 L20,8 V22 H4 Z M14,2 V8 H20 M8,14 H16 M12,10 V18"),
            ("open", "M2,17 L2,4 L9,4 L11,7 L19,7 L19,10 M2,18 L5,10 L22,10 L19,18 Z"),
            ("save", "M3,3 L17,3 L21,7 L21,21 L3,21 Z M7,3 V10 H16 V3 M7,21 V14 H17 V21"),
            ("undo", "M9,4 L3,10 L9,16 M4,10 H15 A5,5 0 0 1 15,20 H11"),
            ("redo", "M15,4 L21,10 L15,16 M20,10 H9 A5,5 0 0 0 9,20 H13")
        })
        {
            var b = Btn(L(key), () => { if (key != "new") Command(key); }, new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(icon), Stroke = Soft, StrokeThickness = 1.8, Width = 24, Height = 24 });
            b.Padding = new(6); b.Background = Brushes.Transparent;
            if (key == "new")
            {
                var blank = Named(new MenuItem { Header = L("blank") }, L("blank"));
                blank.Click += (_, _) => Command("new");
                var from = Named(new MenuItem { Header = L("fromExample") }, L("fromExample"));
                AddExamples(from.Items);
                b.Flyout = new MenuFlyout { Items = { blank, from } };
            }
            b.IsEnabled = key switch { "undo" => vm.History.CanUndo, "redo" => vm.History.CanRedo, _ => true };
            left.Children.Add(b);
        }
        left.Children.Add(ExportControls());
        Place(top, left, 0);
        var right = Row(3);
        right.Children.Add(Appearance.Switch());
        right.Children.Add(Btn(L("settings"), ConfigureSimulation));
        right.Children.Add(Btn(L("materials"), () => EditMaterial(false)));
        var modes = Row(0);
        foreach (bool heat in new[] { false, true })
        {
            var b = Btn(L(heat ? "heat" : "geometry"), () => vm.Mode(heat));
            b.Background = heat == vm.Thermal ? Fg : Brushes.Transparent;
            b.Foreground = heat == vm.Thermal ? Bg : Soft;
            modes.Children.Add(b);
        }
        right.Children.Add(Card(modes, 4, 13));
        var run = Btn(L("run"), vm.Toggle);
        run.Background = Accent; run.Foreground = Ink("#ffffff", "#2A0F1C"); run.Height = 42; run.Width = 112; run.FontWeight = FontWeight.SemiBold;
        right.Children.Add(run);
        var choice = Btn(L("solveMode"), () => { }, "▾");
        var options = new MenuFlyout();
        foreach (bool direct in new[] { false, true })
        {
            var item = new MenuItem { Header = L(direct ? "steady" : "transient") };
            item.Click += (_, _) => vm.StartMode(direct);
            options.Items.Add(item);
        }
        choice.Flyout = options;
        right.Children.Add(choice);
        Button Playback(string key, Action action, string path)
        {
            var icon = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(path),
                Width = 24,
                Height = 24,
                Stroke = Fg,
                StrokeThickness = 2,
                Fill = key == "stop" ? Fg : Brushes.Transparent
            };
            var button = Btn(L(key), action, icon);
            button.Background = PanelColor;
            button.Width = button.Height = 42;
            button.Padding = new(6);
            right.Children.Add(button);
            return button;
        }
        stop = Playback("stop", vm.Stop, "M6,6 H18 V18 H6 Z");
        Place(top, right, 2); header.Content = top;
        var work = new Grid();
        var dock = new StackPanel { Spacing = 3 };
        foreach (var (key, icon) in new[] { ("rect", "▭"), ("circle", "○"), ("polygon", "⬠"), ("fit", "⊡"), ("copy", "⧉"), ("delete", "×") })
        {
            var b = Btn(L(key), () => vm.Tool(key), new StackPanel
            {
                Children ={
                new TextBlock{Text=icon,FontSize=22,HorizontalAlignment=HorizontalAlignment.Center},Label(L(key=="rect"?"short":key),12)}
            });
            b.Background = Brushes.Transparent; b.Width = 64; b.Padding = new(1, 5);
            b.IsEnabled = vm.Model.Spherical && key is "polygon" or "rect" ? false : key == "polygon" ? !vm.Model.OneDimensional : key is "rect" or "circle" or "fit" || vm.Selection >= 0 || (key == "delete" && vm.PointIndex >= 0);
            dock.Children.Add(b);
        }
        var tools = Card(dock, 5, 16); tools.HorizontalAlignment = HorizontalAlignment.Left; tools.VerticalAlignment = VerticalAlignment.Center;
        work.Children.Add(tools); stage.Content = work;
        inspector.Content = Card(Label(L("plate")));
        footer.Content = Card(Label(L("initial")));
        Populate(work, run);
    }
    void AddExamples(ItemCollection items)
    {
        foreach (var id in presets.Concat(round).Concat(variable).Concat(physical))
        {
            if (id == round[0] || id == variable[0] || id == physical[0]) items.Add(new Separator());
            var item = Named(new MenuItem { Header = L(id) }, L(id));
            item.Click += (_, _) => Preset(id);
            items.Add(item);
        }
    }
    void Command(string key)
    {
        if (key == "new")
        {
            var plate = EditorViewModel.Example("hole") with { Cell = 2, Options = new() { Level = MeshLevel.Normal }, Shapes = [], Edges = [new(), new(), new(), new(), new(), new()] };
            vm.Thermal = false;
            vm.Edit(plate);
        }
        else if (key is "undo" or "redo") vm.Undo(key == "redo");
        else FileAction(key);
    }
    // Shows the part. The user starts the simulation.
    void Preset(string key)
    {
        vm.Thermal = false;
        vm.Edit(EditorViewModel.Example(key));
    }
    partial void FileAction(string key);
    partial void Populate(Grid work, Button run);
}
