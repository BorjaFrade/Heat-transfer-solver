global using Avalonia;
global using Avalonia.Controls;
global using Avalonia.Media;
global using Avalonia.Input;
global using Avalonia.Threading;
global using HeatEditor.Core;
global using static HeatEditor.App.Ui;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Styling;
using Avalonia.Platform;
using Avalonia.Automation;
using Avalonia.Layout;
using System.Text.Json;
using System.Globalization;

namespace HeatEditor.App;

public class EditorApp : Application
{
    [STAThread]
    public static void Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.DefaultThreadCurrentCulture;
        AppBuilder.Configure<EditorApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }

    public override void Initialize()
    {
        Name = "HeatSim";
        var theme = new FluentTheme();
        theme.Palettes[ThemeVariant.Light] = new ColorPaletteResources { Accent = Color.Parse("#B02A5F") };
        theme.Palettes[ThemeVariant.Dark] = new ColorPaletteResources { Accent = Color.Parse("#FF7F9F") };
        Styles.Add(theme);
        Appearance.Restore(this);
    }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new EditorWindow();
        base.OnFrameworkInitializationCompleted();
    }
}

static class Ui
{
    public const string Assets = "avares://HeatSim/Assets/";
    static readonly Dictionary<string, string> Text = JsonSerializer.Deserialize<Dictionary<string, string>>(
        AssetLoader.Open(new Uri(Assets + "en.json")))!;
    public static string L(string key) => Text[key];
    public static T Named<T>(T c, string label) where T : Control
    {
        AutomationProperties.SetName(c, label);
        return c;
    }
    public static bool Dark;
    public static SolidColorBrush Ink(string light, string dark) => new(Color.Parse(Dark ? dark : light));
    public static SolidColorBrush Bg => Ink("#EFECF1", "#17131C");
    public static SolidColorBrush PanelColor => Ink("#FFFFFF", "#231D2A");
    public static SolidColorBrush Fg => Ink("#1F1726", "#F3EEF6");
    public static SolidColorBrush Soft => Ink("#665D6E", "#AAA0B3");
    public static SolidColorBrush Line => Ink("#E0DBE4", "#372F40");
    public static SolidColorBrush Field => Ink("#F4F1F6", "#2E2737");
    public static SolidColorBrush Accent => Ink("#B02A5F", "#FF7F9F");
    public static SolidColorBrush Tint => Ink("#FBE6EE", "#43243A");
    public static TextBlock Label(string text, double size = 14, bool bold = false) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
        Foreground = bold ? Fg : Soft,
        VerticalAlignment = VerticalAlignment.Center,
        FontFeatures = FontFeatureCollection.Parse("tnum")
    };
    public static StackPanel Row(double gap = 6) => new() { Orientation = Orientation.Horizontal, Spacing = gap, VerticalAlignment = VerticalAlignment.Center };
    public static Border Card(Control c, int pad = 14, int radius = 20) => new() { Child = c, Background = PanelColor, CornerRadius = new(radius), Padding = new(pad) };
    public static Button Btn(string name, Action action, object? content = null)
    {
        var b = Named(new Button
        {
            Content = content ?? name,
            CornerRadius = new(11),
            Background = Field,
            Foreground = Fg,
            BorderThickness = new(0),
            Padding = new(12, 9),
            FontSize = 14,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        }, name);
        b.Click += (_, _) => action();
        b.GotFocus += (_, _) => { b.BorderBrush = Accent; b.BorderThickness = new(2); };
        b.LostFocus += (_, _) => b.BorderThickness = new(0);
        if (content is not null) ToolTip.SetTip(b, name);
        return b;
    }
    public static void Place(Grid grid, Control c, int col, int row = 0, int span = 1)
    {
        Grid.SetColumn(c, col); Grid.SetRow(c, row); Grid.SetColumnSpan(c, span); grid.Children.Add(c);
    }
}
