using Avalonia.Styling;

namespace HeatEditor.App;

// Follows the system until the user picks a theme. The choice is a local
// preference, so it is not part of the case file.
static class Appearance
{
    static readonly string Preference = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "HeatEditor", "theme.txt");

    public static void Restore(Application app)
    {
        if (Environment.GetEnvironmentVariable("HEAT_EDITOR_REVIEW") != null) return;
        try
        {
            app.RequestedThemeVariant = File.Exists(Preference) ? File.ReadAllText(Preference).Trim() switch
            {
                "Light" => ThemeVariant.Light,
                "Dark" => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            } : ThemeVariant.Default;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// Changes every window of the application, including open menus.
    public static void Toggle(Application app)
    {
        bool dark = !Dark;
        app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        if (Environment.GetEnvironmentVariable("HEAT_EDITOR_REVIEW") != null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Preference)!);
            File.WriteAllText(Preference, dark ? "Dark" : "Light");
        }
        // The theme still applies to this session if it cannot be remembered.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static Button Switch()
    {
        // The icon shows the theme that a click selects.
        var icon = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(Dark
                ? "M16,12 A4,4 0 1 1 8,12 A4,4 0 1 1 16,12 M12,2 V4 M12,20 V22 M2,12 H4 M20,12 H22 M4.9,4.9 L6.3,6.3 M17.7,17.7 L19.1,19.1 M4.9,19.1 L6.3,17.7 M17.7,6.3 L19.1,4.9"
                : "M20,14 A8.5,8.5 0 1 1 10,4 A7,7 0 0 0 20,14 Z"),
            Stroke = Soft,
            StrokeThickness = 1.8,
            Width = 24,
            Height = 24
        };
        var button = Btn(L(Dark ? "lightTheme" : "darkTheme"), () => Toggle(Application.Current!), icon);
        button.Name = "theme";
        button.Padding = new(6);
        button.Background = Brushes.Transparent;
        return button;
    }
}
