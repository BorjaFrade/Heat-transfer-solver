using Avalonia.VisualTree;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using System.Diagnostics;

namespace HeatEditor.App;

public partial class EditorWindow
{
    // Opt-in smoke test running inside the actual desktop window. Do not
    // restore or replace the user's last case during a review.
    async void Review(object? sender, EventArgs args)
    {
        if (Environment.GetEnvironmentVariable("HEAT_EDITOR_REVIEW") is not string directory) return;
        void Capture(string name, Window? window = null)
        {
            var root = (Control)(window ?? this).Content!;
            using var bitmap = new RenderTargetBitmap(new PixelSize((int)root.Bounds.Width, (int)root.Bounds.Height));
            bitmap.Render(root);
            bitmap.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
        }
        try
        {
            ((Control)Content!).IsHitTestVisible = false;
            RequestedThemeVariant = ThemeVariant.Light;
            if (Environment.GetEnvironmentVariable("HEATSIM_SOLID")=="1")
            { await ReviewSolid(directory,(name,window)=>Capture(name,window));Close();return; }
            vm.Mode(false);
            await Task.Delay(500);
            Capture("geometry");
            var settings = new SettingsWindow(vm.Model) { FontFamily = FontFamily, RequestedThemeVariant = ActualThemeVariant };
            var pending = settings.ShowDialog<Plate?>(this);
            await Task.Delay(500);
            Capture("settings", settings);
            var controls = settings.GetVisualDescendants().ToList();
            controls.OfType<Button>().Single(b => b.Name == "Block").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            void Jump(string key) => controls.OfType<Button>().Single(b => b.Name == "jump" + key).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Jump("timeSection");
            controls.OfType<ComboBox>().Single(c => c.Name == "stopAt").SelectedIndex = 2;
            await Task.Delay(350);
            Capture("time", settings);
            Jump("geometry");
            controls.OfType<Expander>().Single().IsExpanded = true;
            await Task.Delay(250);
            var combos = settings.GetVisualDescendants().OfType<ComboBox>();
            combos.Single(c => c.Name == "stepMode").SelectedIndex = 1;
            combos.Single(c => c.Name == "integration").SelectedIndex = (int)Integrator.Implicit;
            controls.OfType<TextBox>().Single(c => c.Name == "spacingMm").Text = "5";
            var linear = combos.Single(c => c.Name == "linear");
            var integration = combos.Single(c => c.Name == "integration");
            linear.SelectedIndex = (int)LinearMethod.LU;
            foreach (int mode in new[] { 1, 0 })
            {
                combos.Single(c => c.Name == "stepMode").SelectedIndex = mode;
                integration.SelectedIndex = (int)Integrator.Explicit;
                if (linear.IsEffectivelyEnabled || linear.Focus())
                    throw new InvalidOperationException("Forward Euler must disable linear solver selection.");
                await Task.Delay(250);
                Capture(mode == 1 ? "explicit-fixed" : "explicit-auto", settings);
                integration.SelectedIndex = (int)Integrator.BDF3;
                if (!linear.IsEffectivelyEnabled || linear.SelectedIndex != (int)LinearMethod.LU)
                    throw new InvalidOperationException("Linear solver selection was not restored.");
            }
            await Task.Delay(500);
            Capture("implicit", settings);
            settings.GetVisualDescendants().OfType<Button>().Single(b => b.IsDefault)
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var configured = await pending.WaitAsync(TimeSpan.FromSeconds(2));
            if (configured?.Options.Geometry != GeometryKind.Block || configured.Options.Dt != 0 || configured.Options.Scheme != Integrator.BDF3 ||
                configured.Options.Method != LinearMethod.LU) throw new InvalidOperationException("Settings failed.");
            var brass = new CustomMaterial("Brass", 110, 8500, 380);
            vm.SaveMaterial(brass, false);
            var dialog = new MaterialDialog(vm, true) { FontFamily = FontFamily, RequestedThemeVariant = ActualThemeVariant };
            var result = dialog.ShowDialog<CustomMaterial?>(this);
            await Task.Delay(300);
            Capture("materials", dialog);
            var apply = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.IsDefault);
            apply.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var saved = await result.WaitAsync(TimeSpan.FromSeconds(2));
            if (saved != brass || !dialog.Apply) throw new InvalidOperationException("Material dialog failed.");
            vm.SaveMaterial(saved, dialog.Apply);
            if (vm.Model.Shapes[vm.Selection].Material != Material.Custom) throw new InvalidOperationException("Material assignment failed.");
            vm.Undo(false);
            vm.Undo(false);
            if (vm.Model.Custom != null) throw new InvalidOperationException("Material undo failed.");
            vm.Select(-2);
            vm.SetEdge(new Edge(Kind.Insulated));
            if (vm.Model.Edges[0].Type != Kind.Insulated) throw new InvalidOperationException("Insulation failed.");
            await Task.Delay(150); Capture("boundaries");
            vm.BeginPoint();
            if (vm.PlacePoint(new Position(33, 25)) || !vm.PlacePoint(new Position(48, 18)))
                throw new InvalidOperationException("Unexpected fixed-cell placement.");
            await Task.Delay(150); Capture("point");
            if (vm.Temperature(new Position(48, 18)) != 100) throw new InvalidOperationException("Missing fixed temperature.");
            vm.RemovePoint();
            vm.Undo(false);
            if (vm.Model.Points.Length != 1) throw new InvalidOperationException("Point undo failed.");
            Console.WriteLine("Fixed points and insulated edges verified.");
            vm.Tool("circle"); vm.Tool("copy"); vm.Tool("delete"); vm.Undo(false); vm.Undo(true);
            Command("new");
            MakeOutline(vm.Model, "L");
            vm.Tool("circle");
            vm.SetShape(vm.Model.Shapes[0] with { X = 18, Y = 20, W = 4 });
            vm.PickSide(new(-1, 0, 0)); vm.PickSide(new(-1, 1, 0), true);
            vm.ApplySides((_, _) => new(Kind.Convection, 20, 100));
            vm.PickSide(new(-1, 5, 0)); vm.ApplySides((_, _) => new(Kind.Temperature, 100));
            vm.PickSide(new(0, 0, 0)); vm.ApplySides((_, _) => new(Heat: 2, Total: true));
            vm.Edit(vm.Model with { Sources = [new(5, Region: -1)], Options = vm.Model.Options with { Grid = true, FinalTime = 2, SteadyTolerance = 0 } });
            var savedBracket = CaseFile.Write(vm.Model);
            vm.Load(CaseFile.Read(savedBracket));
            if (CaseFile.Write(vm.Model) != savedBracket) throw new InvalidOperationException("Bracket round trip failed.");
            vm.Speed = Playback.Max; vm.Toggle();
            var check = Stopwatch.StartNew();
            while (vm.Running && check.Elapsed.TotalSeconds < 10) await Task.Delay(40);
            if (vm.Frame?.AtEnd != true || Math.Abs(vm.Frame.Balance["Region(0)"] - 5) > 1e-7)
                throw new InvalidOperationException("L bracket: " + vm.Frame?.Error);
            Capture("bracket");
            vm.Flux = true; surface?.Repaint(); await Task.Delay(200); Capture("flux"); vm.Flux = false;
            Console.WriteLine("L bracket and applied heat verified.");
            vm.Speed = Playback.Fast;
            foreach (string id in new[] { "hole", "sink", "bridge" })
            {
                Preset(id); vm.Toggle();
                double goal = id == "hole" ? 90 : 10;
                var clock = Stopwatch.StartNew();
                while ((vm.Frame?.Time ?? 0) < goal && vm.Running && clock.Elapsed.TotalSeconds < 25) await Task.Delay(30);
                vm.Toggle();
                Console.WriteLine($"{id}: {vm.Frame?.Time} s in {clock.Elapsed.TotalSeconds} s");
                if (vm.Frame == null || vm.Frame.Time < goal) throw new InvalidOperationException($"{id} {vm.Frame?.Error} {vm.Frame?.Time}");
                if (id == "hole")
                {
                    await Task.Delay(200); Capture("light");
                    foreach (var key in new[] { "map", "traces" })
                        File.WriteAllBytes(Path.Combine(directory, key + ".png"), RenderOutput(key));
                    void ClickTheme() => this.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "theme")
                        .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    // Let the application decide from here on, as in normal use.
                    ClearValue(RequestedThemeVariantProperty);
                    Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
                    await Task.Delay(200); ClickTheme(); await Task.Delay(300);
                    if (ActualThemeVariant != ThemeVariant.Dark || !Dark) throw new InvalidOperationException("Dark theme failed.");
                    ClickTheme(); await Task.Delay(200);
                    if (ActualThemeVariant != ThemeVariant.Light || Dark) throw new InvalidOperationException("Light theme failed.");
                    ClickTheme(); await Task.Delay(300); Capture("dark");
                    var original = vm.Model;
                    vm.Restart();
                    if (!vm.Running || vm.Frame != null || vm.Traces.Any(t => t.Count != 1 || t[0].Time != 0))
                        throw new InvalidOperationException("Restart failed to reset the simulation.");
                    await Task.Delay(300);
                    if (vm.Frame == null || vm.Frame.Time >= goal) throw new InvalidOperationException("Restart did not advance.");
                    stop.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    await Task.Delay(100);
                    if (vm.HasSession || vm.Frame != null || vm.Traces.Any(t => t.Count != 0) || vm.Model != original)
                        throw new InvalidOperationException("Stop failed to clear the session.");
                    Console.WriteLine("Restart and Stop verified.");
                }
            }
            // Exercise the postprocessing path with a completed simulation.
            vm.Speed = Playback.Max;
            Preset("sink");
            if (vm.HasSession || vm.Frame != null || vm.Thermal || stop.IsVisible) throw new InvalidOperationException("The example started by itself.");
            vm.Toggle();
            var watch = Stopwatch.StartNew();
            while (vm.Running && watch.Elapsed.TotalSeconds < 15) await Task.Delay(40);
            var completed = vm.Frame;
            if (stop.IsVisible) throw new InvalidOperationException("A finished run still offers Stop.");
            if (completed?.Steady != true) throw new InvalidOperationException("Sink did not reach steady state.");
            vm.MoveProbe(0, new(5, 35));
            vm.MoveProbe(1, new(25, 40));
            vm.AddProbe(new(40, 42));
            if (vm.Frame != completed || vm.Traces.Length != 3 || vm.Traces.Any(t => t.Count < 3 || t[^1].Time != completed.Time))
                throw new InvalidOperationException("Probe histories lost after steady state.");
            await Task.Delay(200); Capture("probes");
            vm.MoveProbe(1, new(25, 40));
            Seek(.1 * vm.End); await Task.Delay(100);
            double shown = vm.Frame!.Time, wanted = .1 * vm.End;
            if (!vm.Rewound || Math.Abs(shown - wanted) > .02 * vm.End || vm.Frame.Temperature.SequenceEqual(completed.Temperature))
                throw new InvalidOperationException($"Rewind showed {shown} s instead of {wanted} s.");
            Capture("rewind");
            using (var image = TakeScreenshot())
            {
                foreach (bool jpeg in new[] { false, true })
                {
                    string output = Path.Combine(directory, "screenshot." + (jpeg ? "jpg" : "png"));
                    File.WriteAllBytes(output, Snapshots.Encode(image, jpeg));
                    using var read = SkiaSharp.SKBitmap.Decode(output);
                    if (read.Width != image.Width || read.Height != image.Height || read.Width < Bounds.Width) throw new InvalidOperationException("Screenshot failed.");
                }
                if (!vm.Rewound || vm.Frame.Time != shown || !inspector.IsVisible) throw new InvalidOperationException("The screenshot changed the window.");
            }
            Console.WriteLine("Screenshot verified.");
            Seek(0);
            if (vm.Frame.Time != 0 || vm.Frame.Temperature.Any(t => t != vm.Model.Initial && !vm.Model.Edges.Any(e => e.Type == Kind.Temperature && e.Value == t)))
                throw new InvalidOperationException("Rewind did not return to the initial field.");
            Seek(vm.Neighbour(true));
            double second = vm.Frame.Time;
            if (second <= 0 || second > .1 * vm.End) throw new InvalidOperationException("The next instant is missing.");
            Seek(vm.Neighbour(false));
            if (vm.Frame.Time != 0) throw new InvalidOperationException("The previous instant is missing.");
            Seek(vm.End);
            if (vm.Rewound || vm.Frame != completed) throw new InvalidOperationException("The cursor did not return to the last instant.");
            Console.WriteLine("Rewind verified.");
            var filming = Stopwatch.StartNew();
            string film = Path.Combine(directory, "video.mp4");
            if (!await Record(film, 5) || new FileInfo(film).Length < 50000) throw new InvalidOperationException("Video failed.");
            if (vm.Frame != completed || !inspector.IsVisible || header.Content is not Grid) throw new InvalidOperationException("The video changed the window.");
            Console.WriteLine($"Video verified. 180 pictures in {filming.Elapsed.TotalSeconds:F1} s, {new FileInfo(film).Length / 1024} KiB.");
            var cancelled = Record(Path.Combine(directory, "cancelled.mp4"), 5);
            await Task.Delay(300); recording!.Cancel();
            if (await cancelled || recording != null) throw new InvalidOperationException("Video cancel failed.");
            vm.RemoveProbe(2);
            Console.WriteLine("Steady state probe reconstruction verified.");
            Preset("processor");
            if (string.Join("", Enumerable.Range(0, 4).Select(vm.ProbeLetter)) != "ABCD" || vm.ProbeTitle(0) != "A · Chip") throw new InvalidOperationException("Probe marks failed.");
            vm.ChangeProbes(vm.Model.Probes, ["B", "Sink", "x", "Board"], vm.Model.ProbeColors);
            if (string.Join("", Enumerable.Range(0, 4).Select(vm.ProbeLetter)) != "BAxC") throw new InvalidOperationException("Probe marks repeat a name.");
            foreach (var id in round.Concat(variable))
            {
                Preset(id); vm.Toggle();
                watch.Restart();
                while (vm.Running && watch.Elapsed.TotalSeconds < 20) await Task.Delay(40);
                if (vm.Frame is not { Finished: true, Error: null }) throw new InvalidOperationException(id + " failed: " + vm.Frame?.Error);
                if (vm.Traces.Any(t => t.Count < 20)) throw new InvalidOperationException(id + " lost its history.");
                if (id == "fuel-rod" && vm.Traces[0].Max(t => t.Value) < 845) throw new InvalidOperationException("The history missed the highest temperature.");
                await Task.Delay(180); Capture(id);
                Console.WriteLine(id + " verified.");
            }
            Preset("chip"); openSource = 0; vm.Select(0);
            foreach (var type in Enum.GetValues<VariationKind>())
            {
                await Task.Delay(150);
                var overTime = this.GetVisualDescendants().OfType<ComboBox>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == L("overTime"));
                overTime.SelectedIndex = 1 + (int)type;
                if (vm.Model.Sources[0].Variation is not { Valid: true } v || v.Type != type || v.Periodic && vm.Model.Options.FinalTime == 0)
                    throw new InvalidOperationException(type + " source was not applied.");
                await Task.Delay(150); Capture("source-" + type.ToString().ToLowerInvariant());
            }
            for (int i = 0; i < 4; i++) vm.Undo(false);
            if (vm.Model.Sources[0].Variation != null || vm.Model.Options.FinalTime != 0) throw new InvalidOperationException("Source undo failed.");
            Console.WriteLine("Variable sources verified.");
            foreach (var kind in new[] { GeometryKind.Block, GeometryKind.Bar, GeometryKind.Cylinder, GeometryKind.Sphere })
            {
                var test = EditorViewModel.Example("hole") with
                {
                    Cell = 2,
                    Shapes = [],
                    Options = new()
                    {
                        Geometry = kind,
                        Scheme = Integrator.Implicit,
                        Method = LinearMethod.CG,
                        Dt = .2,
                        FinalTime = 2,
                        SteadyTolerance = 0,
                        InnerRadius = 5,
                        Grid = true
                    }
                };
                test.Edges[4] = new Edge(Kind.Temperature, 70);
                // Round parts are circles on a plate or spheres of a given diameter.
                if (kind == GeometryKind.Cylinder) test = CaseFile.Read(CaseFile.Write(test));
                if (kind == GeometryKind.Sphere) test = (test with { Options = test.Options with { InnerRadius = 0 } }).AsSphere(60, 20)
                    .ChangeSides([new(-1, 0, 0)], (_, _) => new Edge(Kind.Convection, 90, 400));
                vm.Load(test); vm.Toggle();
                watch.Restart();
                while (vm.Running && watch.Elapsed.TotalSeconds < 10) await Task.Delay(40);
                if (vm.Frame?.AtEnd != true || vm.Frame.Time != 2) throw new InvalidOperationException(kind + " failed: " + vm.Frame?.Error);
                if (kind == GeometryKind.Block)
                {
                    var slice = this.GetVisualDescendants().OfType<Slider>().Single(s => s.Name == "slice");
                    foreach (int layer in new[] { 0, test.Nz - 1 })
                    {
                        slice.Value = layer; await Task.Delay(150); Capture("slice-" + layer);
                        if (vm.SliceIndex != layer || !slice.IsAttachedToVisualTree()) throw new InvalidOperationException("Slice slider failed.");
                    }
                }
                vm.ShowSlice(test.Nz / 2);
                await Task.Delay(180); Capture(kind.ToString().ToLowerInvariant());
                File.WriteAllBytes(Path.Combine(directory, kind + "-plot.png"), RenderOutput("map"));
                Console.WriteLine(kind + " final time verified.");
            }
            Command("new");
            if (vm.Model.Shapes.Length != 0 || vm.Model.Edges.Any(e => e.Type != Kind.Insulated) || vm.Thermal || vm.Running)
                throw new InvalidOperationException("Expected a blank insulated plate in geometry mode.");
            vm.Tool("rect");
            string file = Path.Combine(directory, Guid.NewGuid() + ".json");
            WriteLocal(file, vm.Model);
            vm.Load(CaseFile.Read(File.ReadAllText(file)));
            if (CaseFile.Write(vm.Model) != File.ReadAllText(file)) throw new InvalidDataException(file);
            File.Delete(file);
            if (Environment.GetEnvironmentVariable("HEATSIM_LARGE") == "1")
            {
                var wall = new Plate(512,512,1,Material.Steel,0,[],
                    [new(Kind.Temperature,10),new(Kind.Temperature,20),new(),new(),new(),new()],
                    [new(256,256)]);
                vm.Load(wall);
                vm.StartMode(true);
                await Task.Delay(250);
                if (!vm.Running) throw new InvalidOperationException("Large solve ended before cancellation.");
                watch.Restart();
                vm.Stop();
                Console.WriteLine($"Large plate Stop returned in {watch.Elapsed.TotalMilliseconds:F2} ms.");
                if (vm.HasSession || watch.Elapsed.TotalSeconds >= .2)
                    throw new InvalidOperationException("Slow Stop.");
                vm.StartMode(true);
                watch.Restart();
                int ticks=0;
                while (vm.Running && watch.Elapsed.TotalSeconds < 60) { await Task.Delay(50); ticks++; }
                if (ticks < 3 || vm.Frame is not { Steady:true, Temperature.Length: >=500000 } ||
                    vm.Temperature(wall.Probes[0]) is not double t || Math.Abs(t-15)>1e-6 ||
                    vm.Traces.Any(series=>series.Count>0))
                    throw new InvalidOperationException("Large steady solve failed. "+vm.Frame?.Error);
                Console.WriteLine($"Large plate {vm.Frame.Temperature.Length} nodes, {ticks} UI updates, centre {t:G8} °C.");
                Capture("large-steady");
            }
            vm.Mode(false);
            var vertices=Enumerable.Range(0,5000).Select(i=>new Position(50+50*Math.Cos(Math.Tau*i/5000),50+50*Math.Sin(Math.Tau*i/5000))).ToArray();
            var large=new Plate(100,100,5,Material.Steel,20,[],[new(),new(),new(),new(),new(),new()],[])
                {Outline=Shape.Polygon(vertices,Material.Steel)};
            vm.Load(large);
            await Task.Delay(350);
            watch.Restart();
            for(int i=0;i<20;i++) { vm.PickSide(new(-1,i*200,0)); await Task.Delay(16); }
            Console.WriteLine($"5000 sides, 20 selections including 16 ms delays in {watch.ElapsedMilliseconds} ms.");
            Capture("cad-large");
            var doc=new ACadSharp.CadDocument();
            doc.Header.InsUnits=ACadSharp.Types.Units.UnitsType.Millimeters;
            doc.Entities.Add(new ACadSharp.Entities.Circle(new CSMath.XYZ(0,0,0),20));
            using var bytes=new MemoryStream();
            ACadSharp.IO.DxfWriter.Write(bytes,doc,false);
            var cad=new CadImport(large,()=>new MemoryStream(bytes.ToArray()),false,Path.Combine(directory,"test-materials.json"));
            var importResult=cad.ShowDialog<Plate?>(this);
            for(int i=0;i<80 && !cad.GetVisualDescendants().OfType<ComboBox>().Any(b=>b.Items.Count>10);i++)
                await Task.Delay(50);
            var layerMaterial=cad.GetVisualDescendants().OfType<ComboBox>().First(b=>b.Items.Count>10);
            layerMaterial.SelectedItem="FR-4";
            await Task.Delay(800);
            Capture("cad",cad);
            var importButton=cad.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="importDrawing");
            if (!importButton.IsEnabled) throw new InvalidOperationException("CAD preview failed.");
            importButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            vm.Edit((await importResult)!);
            if (vm.Model.Outline?.Circle!=true || vm.Model.Spec(vm.Model.Base).Name!="FR-4") throw new InvalidOperationException("Import failed.");
            vm.Undo(false);
            if (vm.Model.Outline?.Sides().Length!=5000) throw new InvalidOperationException("Import undo failed.");
            var library=new LibraryWindow(large,-1,true,Path.Combine(directory,"test-materials.json"));
            var chosen=library.ShowDialog<Plate?>(this);
            await Task.Delay(250);
            var search=library.GetVisualDescendants().OfType<TextBox>().Single(b=>b.PlaceholderText==L("findMaterial"));
            search.Text="FR-4";
            await Task.Delay(200);
            Capture("library",library);
            library.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="useMaterial")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var board=await chosen.WaitAsync(TimeSpan.FromSeconds(2));
            if (board==null || board.Conductivity(board.Base)!=.3) throw new InvalidOperationException("Library assignment failed.");
            vm.Edit(board);
            vm.Undo(false);
            if(vm.Model.Base!=Material.Steel) throw new InvalidOperationException("Library undo failed.");
            foreach(string name in new[]{"radiative-plate","thermal-cycle"}){
                var example=CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"examples",name+".json")));
                var physics=new PhysicsWindow(example){FontFamily=FontFamily,RequestedThemeVariant=ActualThemeVariant};
                var physicsResult=physics.ShowDialog<Plate?>(this);
                await Task.Delay(350);
                Capture(name,physics);
                physics.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="applyPhysics")
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                if((await physicsResult.WaitAsync(TimeSpan.FromSeconds(2)))?.Physics==null)throw new InvalidOperationException("Thermal conditions lost.");
            }
            await ReviewExports(directory, Capture);
            Console.WriteLine("Review complete");
        }
        catch (Exception e) { Console.Error.WriteLine(e); Environment.ExitCode = 1; }
        Close();
    }

    // The dialogs are filled in like a user would, without the file picker.
    async Task ReviewExports(string directory, Action<string, Window?> capture)
    {
        foreach (var name in new[] { "processor", "radiative-plate", "thermal-cycle", "block", "chip", "hollow-sphere" })
        {
            vm.Edit(CaseFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", name + ".json"))));
            vm.StartMode(name == "chip");
            for (int i = 0; i < 1200 && vm.Live?.Finished != true; i++) await Task.Delay(25);
            if (vm.Live is not { Finished: true, Error: null }) throw new InvalidOperationException("Export run failed: " + name);
            var report = ExportWindow.Report(this, Source());
            var closed = report.ShowDialog(this);
            await Task.Delay(250);
            if (name == "processor") capture("export-report", report);
            string pdf = Path.Combine(directory, name + ".pdf");
            await report.WriteReport(pdf, L(name), "HeatSim review", name == "processor" ? "Automatic review of the report." : "");
            if (new FileInfo(pdf).Length < 20000) throw new InvalidOperationException("Report failed: " + name);
            report.Close(); await closed;
            var data = ExportWindow.Data(this, Source());
            closed = data.ShowDialog(this);
            await Task.Delay(150);
            if (name == "processor")
            {
                data.GetVisualDescendants().OfType<RadioButton>().Single(b => b.Name == "dataNodes").IsChecked = true;
                await Task.Delay(150);
                capture("export-data", data);
            }
            string folder = Path.Combine(directory, name + "-data");
            await data.WriteData(new RawData(vm.Model) { AllNodes = true, Every = 5 }, folder);
            if (File.ReadLines(Path.Combine(folder, "temperatures.csv")).Count() < (vm.Direct ? 2 : 3)) throw new InvalidOperationException("Data export failed: " + name);
            data.Close(); await closed;
        }
        var menu = (MenuFlyout)header.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "export").Flyout!;
        if (menu.Items.OfType<MenuItem>().Count() != 6) throw new InvalidOperationException("Export menu is incomplete.");
    }
}
