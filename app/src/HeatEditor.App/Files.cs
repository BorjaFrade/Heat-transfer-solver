using Avalonia.Platform.Storage;
using Avalonia.Interactivity;
using System.Text.Json;

namespace HeatEditor.App;

public partial class EditorWindow
{
    static readonly string Last = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "HeatEditor", "last.json");
    static readonly FilePickerFileType Json = new("JSON") { Patterns = ["*.json"], AppleUniformTypeIdentifiers = ["public.json"] };
    // The first filter is active when the dialog opens, so list every readable type.
    static readonly FilePickerFileType Supported = new(L("supportedFiles")) { Patterns = ["*.json", "*.stl", "*.STL", "*.obj", "*.OBJ", "*.dxf", "*.DXF", "*.dwg", "*.DWG"] };
    static readonly string PlaybackFile = Path.Combine(Path.GetDirectoryName(Last)!, "playback.txt");
    bool restored;
    void ConnectFiles()
    {
        AddHandler(KeyDownEvent, Shortcut, RoutingStrategies.Tunnel);
        if (Environment.GetEnvironmentVariable("HEAT_EDITOR_REVIEW") != null) return;
        Opened += async (_, _) =>
        {
            try
            {
                if (File.Exists(PlaybackFile) && Enum.TryParse<Playback>(File.ReadAllText(PlaybackFile), out var speed) && Enum.IsDefined(speed))
                    vm.Speed = speed;
                if (File.Exists(Last))
                {
                    var p = CaseFile.Read(File.ReadAllText(Last), out var replaced);
                    vm.Load(p);
                    if (replaced) await MigrationNotice();
                }
                restored = true;
            }
            catch (Exception e) { await Report(e); }
        };
        Closing += async (_, e) =>
        {
            if (!restored) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Last)!);
                WriteLocal(Last, vm.Model);
                File.WriteAllText(PlaybackFile, vm.Speed.ToString());
            }
            catch (Exception error)
            {
                e.Cancel = true; restored = false;
                await Report(error);
            }
        };
    }

    static void WriteLocal(string path, Plate plate)
    {
        string temp = path + "." + Guid.NewGuid() + ".tmp";
        File.WriteAllText(temp, CaseFile.Write(plate with {Embedded=true}));
        File.Move(temp, path, true);
    }
    Task MigrationNotice() => Message(L("migrationTitle"), L("migrationInfo"));
    Task Report(Exception error)
    {
        string detail = error switch
        {
            JsonException json => L("field") + ": " + (json.Path ?? "$") + " · JSON " + (json.LineNumber + 1),
            InvalidDataException => L("field") + ": " + error.Message,
            _ => error.Message
        };
        return Message(L("error"), detail);
    }

    async Task Message(string title, string detail)
    {
        var dialog = new Window
        {
            Title = L("title"),
            Width = 440,
            SizeToContent = SizeToContent.Height,
            Background = Bg,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontFamily = FontFamily
        };
        var msg = Label(detail); msg.TextWrapping = TextWrapping.Wrap;
        dialog.Content = new StackPanel
        {
            Margin = new(22),
            Spacing = 16,
            Children ={
            Label(title,16,true),msg,Btn(L("close"),dialog.Close)}
        };
        await dialog.ShowDialog(this);
    }

    async partial void FileAction(string key)
    {
        try
        {
            if (key == "open")
            {
                var files = await StorageProvider.OpenFilePickerAsync(new() { Title = L("open"), FileTypeFilter = [Supported, Json, new(L("solidFiles")) { Patterns=["*.stl","*.STL","*.obj","*.OBJ"] }, new(L("cadDxf")) { Patterns=["*.dxf","*.DXF"] }, new(L("cadDwg")) { Patterns=["*.dwg","*.DWG"] }] });
                if (files.Count == 0) return;
                using var file = files[0];
                string ext=Path.GetExtension(file.Name).ToLowerInvariant();
                if(ext is ".stl" or ".obj")
                {
                    async Task<byte[]> Load(CancellationToken token)
                    {
                        await using var stream=await file.OpenReadAsync();
                        using var data=new MemoryStream();
                        byte[] buffer=new byte[65536];
                        int n;
                        while((n=await stream.ReadAsync(buffer,token))!=0)
                        {
                            if(data.Length+n>SolidImport.Limit)throw new InvalidDataException("64 MiB");
                            await data.WriteAsync(buffer.AsMemory(0,n),token);
                        }
                        return data.ToArray();
                    }
                    var solid=new SolidWindow(file.Name,ext==".obj",Load){FontFamily=FontFamily,RequestedThemeVariant=ActualThemeVariant};
                    await solid.ShowDialog(this);
                    return;
                }
                if (ext is ".dxf" or ".dwg")
                {
                    await using var input=await file.OpenReadAsync();
                    using var data=new MemoryStream();
                    await input.CopyToAsync(data);
                    var dialog=new CadImport(vm.Model,()=>new MemoryStream(data.GetBuffer(),0,(int)data.Length,false),ext==".dwg")
                        { FontFamily=FontFamily, RequestedThemeVariant=ActualThemeVariant };
                    if (await dialog.ShowDialog<Plate?>(this) is { } imported)
                    {
                        vm.Thermal=false; vm.Magnification=1; vm.Pan=default;
                        vm.Edit(imported); restored=true;
                    }
                    return;
                }
                using var reader = new StreamReader(await file.OpenReadAsync());
                var text=await reader.ReadToEndAsync();
                bool isSolid=await Task.Run(()=>{
                    using var document=JsonDocument.Parse(text);
                    return document.RootElement.TryGetProperty("solid",out _);
                });
                if(isSolid)
                {
                    var solid=new SolidWindow(file.Name,false,json:text){FontFamily=FontFamily,RequestedThemeVariant=ActualThemeVariant};
                    await solid.ShowDialog(this);
                    return;
                }
                var model = CaseFile.Read(text,out var replaced);
                vm.Edit(model);
                if (replaced) await MigrationNotice();
                restored = true;
            }
            else
            {
                using var file = await StorageProvider.SaveFilePickerAsync(new()
                {
                    Title = L("save"),
                    DefaultExtension = "json",
                    SuggestedFileName = "plate.json",
                    FileTypeChoices = [Json]
                });
                if (file == null) return;
                if (file.TryGetLocalPath() is string path) WriteLocal(path, vm.Model);
                else
                {
                    await using var stream = await file.OpenWriteAsync();
                    stream.SetLength(0);
                    await using var writer = new StreamWriter(stream);
                    await writer.WriteAsync(CaseFile.Write(vm.Model with {Embedded=true}));
                }
            }
        }
        catch (Exception e) { await Report(e); }
    }

    void Shortcut(object? sender, KeyEventArgs e)
    {
        if (vm.DrawKey(e.Key)) { e.Handled = true; return; }
        if (e.Key == Key.Escape && vm.PlacingProbe) { vm.BeginProbe(); e.Handled = true; return; }
        if (e.Key == Key.Escape && vm.PlacingPoint) { vm.BeginPoint(); e.Handled = true; return; }
        bool mod = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        if (mod && e.Key is Key.O or Key.S) Command(e.Key == Key.O ? "open" : "save");
        else if (e.Source is TextBox) return;
        else if (mod && e.Key == Key.Z) vm.Undo(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        else if (e.Key is Key.Delete or Key.Back) vm.Tool("delete");
        else if (e.Key == Key.Space) vm.Toggle();
        else return;
        e.Handled = true;
    }
}
