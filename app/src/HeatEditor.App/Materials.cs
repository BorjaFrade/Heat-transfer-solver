using Avalonia.Layout;
using System.Globalization;

namespace HeatEditor.App;

public partial class EditorViewModel
{
    // One history entry covers both the property changes and optional assignment.
    public void SaveMaterial(CustomMaterial material, bool apply)
    {
        var next = Model with { Custom = material };
        if (apply && Selection == -1) next = next with { Base = Material.Custom };
        if (apply && Selection >= 0)
        {
            var shape = next.Shapes[Selection] with { Material = Material.Custom };
            next = next with { Shapes = Replace(next.Shapes, Selection, shape) };
        }
        if (next != Model) Edit(next, Selection);
    }
}

public partial class EditorWindow
{
    internal static string MaterialName(Plate plate, Material m) => m == Material.Custom && plate.Custom != null
        ? plate.Custom.Name : L(m.ToString().ToLowerInvariant());

    async void EditMaterial(bool assign)
    {
        var dialog = new MaterialDialog(vm, assign) { FontFamily = FontFamily, RequestedThemeVariant = ActualThemeVariant };
        if (await dialog.ShowDialog<CustomMaterial?>(this) is { } result)
            vm.SaveMaterial(result, dialog.Apply);
    }
}

sealed class MaterialDialog : Window
{
    readonly TextBox name, conductivity, density, specificHeat;
    readonly TextBlock capacity = Label("", 14, true);
    readonly Button save, apply;
    readonly List<(TextBlock Error, Func<string?> Validate)> checks = [];
    public bool Apply { get; private set; }

    public MaterialDialog(EditorViewModel vm, bool assign)
    {
        Title = L("materials");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Background = Bg;
        Foreground = Fg;
        var panel = new StackPanel { Spacing = 10 };
        var note = Label(L("customNote"), 13);
        note.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(Label(L("customTitle"), 21, true));
        panel.Children.Add(note);
        var current = vm.Model.Custom;
        name = FieldBox("materialName", current?.Name ?? "");
        name.PlaceholderText = L("nameHint");
        conductivity = FieldBox("conductivity", current?.Conductivity.ToString() ?? "");
        density = FieldBox("density", current?.Density.ToString() ?? "");
        specificHeat = FieldBox("specificHeat", current?.SpecificHeat.ToString() ?? "");
        panel.Children.Add(Label(L("volumetric"), 13));
        panel.Children.Add(capacity);

        int index = vm.Selection;
        if (index >= -1)
        {
            var target = index == -1 ? L("plate") : L(vm.Model.Shapes[index].Circle ? "circle" : "rect") + " " + (index + 1);
            panel.Children.Add(Label(L("target") + " · " + target, 13));
        }
        var buttons = Row(8);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var cancel = Btn(L("cancel"), () => Close());
        cancel.IsCancel = true;
        save = Btn(L("save"), () => Submit(false));
        apply = Btn(L("applyMaterial"), () => Submit(true));
        apply.IsVisible = index >= -1;
        var primary = assign && apply.IsVisible ? apply : save;
        primary.Background = Accent;
        primary.Foreground = Ink("#ffffff", "#2a0f1c");
        primary.IsDefault = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        buttons.Children.Add(apply);
        panel.Children.Add(buttons);
        var card = Card(panel, 22);
        card.Margin = new(12);
        Content = card;
        ValidateFields(false);
        Opened += (_, _) => name.Focus();

        TextBox FieldBox(string key, string initial)
        {
            var field = Named(new TextBox { Text = initial, Foreground = Fg, Background = Field, CornerRadius = new(10) }, L(key));
            var error = Label("", 12);
            error.Foreground = Accent;
            error.IsVisible = false;
            panel.Children.Add(new StackPanel { Spacing = 3, Children = { Label(L(key), 13), field, error } });
            checks.Add((error, () => key == "materialName"
                ? CustomMaterial.ValidName(field.Text ?? "") ? null : L("nameError")
                : Value(field) is >= CustomMaterial.Min and <= CustomMaterial.Max
                    ? null : string.Format(L("invalid"), CustomMaterial.Min, CustomMaterial.Max)));
            field.TextChanged += (_, _) => ValidateFields(false);
            field.LostFocus += (_, _) => { error.IsVisible = true; ValidateFields(false); };
            return field;
        }
    }

    static double Value(TextBox field) => double.TryParse(field.Text?.Replace(',', '.'),
        NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : double.NaN;

    bool ValidateFields(bool show)
    {
        bool valid = true;
        foreach (var (error, check) in checks)
        {
            var message = check();
            error.Text = message;
            error.IsVisible = message != null && (show || error.IsVisible);
            valid &= message == null;
        }
        double rc = Value(density) * Value(specificHeat);
        capacity.Text = double.IsFinite(rc) && rc > 0 ? $"{rc:G6} J/(m³·K)" : "—";
        return valid;
    }

    void Submit(bool assign)
    {
        if (!ValidateFields(true)) return;
        Apply = assign;
        Close(new CustomMaterial(name.Text!.Trim(), Value(conductivity), Value(density), Value(specificHeat)));
    }
}
