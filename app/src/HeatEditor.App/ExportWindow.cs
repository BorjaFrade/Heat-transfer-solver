using System.Globalization;
using Avalonia.Platform.Storage;

namespace HeatEditor.App;

/// A finished or paused run that can be exported.
sealed record ExportSource(Plate Plate, double End, bool Direct, RunStats? Stats, int Layer = -1, SkiaSharp.SKBitmap? Picture = null);

/// Options and progress of the data export and of the PDF report. Both repeat
/// the run in the background, so they contain every step.
sealed class ExportWindow : Window
{
    static readonly string AuthorFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HeatEditor", "author.txt");
    readonly ExportSource source;
    readonly StackPanel form = new() { Spacing = 8 };
    readonly ProgressBar bar = new() { Minimum = 0, Maximum = 1, Height = 8, IsVisible = false };
    readonly TextBlock status = Label("", 13);
    readonly Button go, close, open;
    CancellationTokenSource? working;
    string? written;

    ExportWindow(Window owner, ExportSource s, string title, string action, Func<Task> run)
    {
        source = s;
        Title = title; Width = 500; SizeToContent = SizeToContent.Height; CanResize = false; Background = Bg; Foreground = Fg;
        FontFamily = owner.FontFamily; RequestedThemeVariant = owner.ActualThemeVariant; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        status.TextWrapping = TextWrapping.Wrap;
        go = Btn(action, () => _ = Go(run)); go.Name = "exportGo"; go.Background = Accent; go.Foreground = Ink("#FFFFFF", "#240F18"); go.IsDefault = true;
        close = Btn(L("cancel"), () => { if (working != null) working.Cancel(); else Close(); }); close.Name = "exportClose"; close.IsCancel = true;
        open = Btn(L("openResult"), () => _ = Launch()); open.IsVisible = false;
        var buttons = Row(8); buttons.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
        buttons.Children.Add(open); buttons.Children.Add(close); buttons.Children.Add(go);
        Content = new Border { Background = Bg, Padding = new(18), Child = new StackPanel { Spacing = 12, Children = { form, bar, status, buttons } } };
        Closed += (_, _) => working?.Cancel();
    }
    void Finished(string path) { written = path; status.Text = string.Format(L("exported"), path); open.IsVisible = true; SetText(close, L("close")); go.IsVisible = false; }
    static void SetText(Button b, string text) { b.Content = text; Named(b, text); }
    async Task Launch()
    {
        if (written == null) return;
        if (Directory.Exists(written)) await Launcher.LaunchDirectoryInfoAsync(new(written)); else await Launcher.LaunchFileInfoAsync(new(written));
    }
    async Task Go(Func<Task> run)
    {
        if (working != null) return;
        try { await run(); }
        catch (OperationCanceledException) { status.Text = L("cancelled3"); }
        catch (Exception e) { status.Text = e.Message; }
    }
    /// Runs `job` away from the window, with a progress bar and Cancel.
    internal async Task<T> Repeat<T>(Func<Action<double>, CancellationToken, T> job)
    {
        using var stop = working = new CancellationTokenSource();
        form.IsEnabled = go.IsEnabled = false; bar.IsVisible = true; bar.Value = 0; status.Text = L("exporting");
        try { return await Task.Run(() => job(v => Dispatcher.UIThread.Post(() => bar.Value = v), stop.Token), stop.Token); }
        finally { working = null; form.IsEnabled = go.IsEnabled = true; bar.IsVisible = false; }
    }
    void Note(string text) { var note = Label(text, 13); note.TextWrapping = TextWrapping.Wrap; form.Children.Add(note); }
    T Add<T>(string key, T control) where T : Control { form.Children.Add(Label(L(key), 13)); control.Name = key; form.Children.Add(Named(control, L(key))); return control; }

    public static ExportWindow Data(Window owner, ExportSource s)
    {
        ExportWindow window = null!;
        RadioButton nodes = null!; ComboBox format = null!; TextBox every = null!;
        bool Csv() => format.SelectedIndex == 0;
        int Every() => int.TryParse(every.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n is >= 1 and <= 1000000 ? n : throw new InvalidDataException(L("every") + " · " + string.Format(L("invalid"), 1, 1000000));
        window = new(owner, s, L("dataTitle"), L("saveAs"), async () =>
        {
            var raw = new RawData(s.Plate) { AllNodes = nodes.IsChecked == true, Every = Every(), Format = Csv() ? RawFormat.Csv : RawFormat.Json };
            string path;
            if (Csv())
            {
                var folders = await window.StorageProvider.OpenFolderPickerAsync(new() { Title = L("dataTitle") });
                if (folders.FirstOrDefault()?.TryGetLocalPath() is not string folder) return;
                path = Path.Combine(folder, "HeatSim-data-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            }
            else
            {
                using var file = await window.StorageProvider.SaveFilePickerAsync(new() { Title = L("dataTitle"), SuggestedFileName = "HeatSim-data.json", DefaultExtension = "json", FileTypeChoices = [new("JSON") { Patterns = ["*.json"], AppleUniformTypeIdentifiers = ["public.json"] }] });
                if (file?.TryGetLocalPath() is not string local) return;
                path = local;
            }
            await window.WriteData(raw, path);
        });
        window.Note(L("dataNote"));
        var probes = new RadioButton { Content = L("dataProbes"), GroupName = "content", IsChecked = true, Name = "dataProbes" };
        nodes = new RadioButton { Content = L("dataNodes"), GroupName = "content", Name = "dataNodes" };
        window.form.Children.Add(probes); window.form.Children.Add(nodes);
        format = window.Add("dataFormat", new ComboBox { ItemsSource = new[] { L("dataCsv"), L("dataJson") }, SelectedIndex = 0, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch });
        every = window.Add("every", new TextBox { Text = "1", Background = Field });
        var size = Label("", 13); size.TextWrapping = TextWrapping.Wrap; window.form.Children.Add(size);
        void Estimate()
        {
            try
            {
                long steps = s.Direct ? 1 : (s.Stats?.Steps ?? 0) / Every() + 2;
                long count = s.Plate.Probes.Length + 8 + (nodes.IsChecked == true ? s.Stats?.Unknowns ?? s.Plate.Count : 0);
                double bytes = (double)steps * count * RawData.NumberSize;
                size.Text = string.Format(CultureInfo.InvariantCulture, L("dataSize"), steps, bytes < 1e6 ? $"{Math.Max(1, bytes / 1e3):F0} KB" : bytes < 1e9 ? $"{bytes / 1e6:F0} MB" : $"{bytes / 1e9:F1} GB");
                size.Foreground = bytes > 1e9 ? Accent : Soft;
            }
            catch (InvalidDataException e) { size.Text = e.Message; size.Foreground = Accent; }
        }
        nodes.IsCheckedChanged += (_, _) => Estimate(); every.TextChanged += (_, _) => Estimate(); Estimate();
        return window;
    }
    internal async Task WriteData(RawData raw, string path)
    {
        try { await Repeat((report, stop) => raw.Write(path, source.End, source.Direct, report, stop)); }
        catch
        {
            // An incomplete export would look like a complete one.
            if (raw.Format == RawFormat.Json) File.Delete(path);
            else foreach (var name in RawData.Files) File.Delete(Path.Combine(path, name));
            if (raw.Format == RawFormat.Csv && Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path);
            throw;
        }
        Finished(path);
    }

    public static ExportWindow Report(Window owner, ExportSource s)
    {
        ExportWindow window = null!; TextBox title = null!, author = null!, notes = null!;
        window = new(owner, s, L("reportTitle"), L("saveAs"), async () =>
        {
            using var file = await window.StorageProvider.SaveFilePickerAsync(new() { Title = L("reportTitle"), SuggestedFileName = "HeatSim-report.pdf", DefaultExtension = "pdf", FileTypeChoices = [new("PDF") { Patterns = ["*.pdf"], AppleUniformTypeIdentifiers = ["com.adobe.pdf"], MimeTypes = ["application/pdf"] }] });
            if (file?.TryGetLocalPath() is not string path) return;
            await window.WriteReport(path, title.Text ?? "", author.Text ?? "", notes.Text ?? "");
            try { Directory.CreateDirectory(Path.GetDirectoryName(AuthorFile)!); File.WriteAllText(AuthorFile, author.Text ?? ""); } catch (IOException) { }
        });
        window.Note(L("reportNote"));
        title = window.Add("reportName", new TextBox { Text = L("reportDefault"), Background = Field });
        string known = ""; try { if (File.Exists(AuthorFile)) known = File.ReadAllText(AuthorFile); } catch (IOException) { }
        author = window.Add("reportAuthor", new TextBox { Text = known, Background = Field });
        notes = window.Add("reportNotes", new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 90, Background = Field });
        return window;
    }
    internal async Task WriteReport(string path, string title, string author, string notes)
    {
        await Repeat((report, stop) =>
        {
            var data = ReportData.Collect(source.Plate, source.End, source.Direct, report, stop) with
            { Title = title.Trim() == "" ? L("reportDefault") : title.Trim(), Author = author.Trim(), Notes = notes, Stats = source.Stats, Layer = source.Layer, Picture = source.Picture };
            // Write the whole file before replacing an older one.
            using var memory = new MemoryStream();
            int pages = PdfReport.Write(memory, data);
            File.WriteAllBytes(path, memory.ToArray());
            return pages;
        });
        Finished(path);
    }
}

/// The Export button of both windows.
static class ExportMenu
{
    public static Button Create(Action model, Action data, Action report, Action<int> video, Action screenshot, params (string Title, Action Run, bool Enabled)[] more)
    {
        var menu = new MenuFlyout();
        void Add(ItemCollection items, string title, Action run, bool enabled = true)
        {
            var item = Named(new MenuItem { Header = title, IsEnabled = enabled }, title);
            item.Click += (_, _) => run(); items.Add(item);
        }
        Add(menu.Items, L("exportModel"), model);
        Add(menu.Items, L("exportData"), data);
        Add(menu.Items, L("exportReport"), report);
        var film = Named(new MenuItem { Header = L("exportVideo") }, L("exportVideo"));
        foreach (int seconds in Film.Lengths) Add(film.Items, string.Format(L("videoLength"), seconds), () => video(seconds));
        menu.Items.Add(film);
        Add(menu.Items, L("exportScreenshot"), screenshot);
        menu.Items.Add(new Separator());
        var other = Named(new MenuItem { Header = L("exportMore") }, L("exportMore"));
        foreach (var (title, run, enabled) in more) Add(other.Items, title, run, enabled);
        menu.Items.Add(other);
        var button = Btn(L("export"), () => { }, L("export") + " ▾");
        button.Background = PanelColor; button.Flyout = menu; button.Name = "export";
        return button;
    }
}
