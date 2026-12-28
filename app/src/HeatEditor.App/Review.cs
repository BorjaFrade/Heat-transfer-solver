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
        void Capture(string name)
        {
            var root = (Control)Content!;
            using var bitmap = new RenderTargetBitmap(new PixelSize((int)root.Bounds.Width, (int)root.Bounds.Height));
            bitmap.Render(root);
            bitmap.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
        }
        try
        {
            ((Control)Content!).IsHitTestVisible = false;
            RequestedThemeVariant = ThemeVariant.Light;
            vm.Mode(false);
            await Task.Delay(500);
            Capture("geometry");
            vm.Tool("circle"); vm.Tool("copy"); vm.Tool("delete"); vm.Undo(false); vm.Undo(true);
            foreach (string id in new[] { "hole", "sink", "bridge" })
            {
                vm.Load(EditorViewModel.Example(id)); vm.Toggle();
                double goal = id == "hole" ? 90 : 10;
                var clock = Stopwatch.StartNew();
                while ((vm.Frame?.Time ?? 0) < goal && vm.Running && clock.Elapsed.TotalSeconds < 25) await Task.Delay(30);
                vm.Toggle();
                Console.WriteLine($"{id}: {vm.Frame?.Time} s in {clock.Elapsed.TotalSeconds} s");
                if (vm.Frame == null || vm.Frame.Time < goal) throw new InvalidOperationException(id);
                if (id == "hole")
                {
                    await Task.Delay(200); Capture("light");
                    foreach (var key in new[] { "map", "traces" })
                        File.WriteAllBytes(Path.Combine(directory, key + ".png"), RenderOutput(key));
                    RequestedThemeVariant = ThemeVariant.Dark;
                    await Task.Delay(300); Capture("dark");
                }
            }
            Command("new"); vm.Tool("rect");
            string file = Path.Combine(directory, Guid.NewGuid() + ".json");
            WriteLocal(file, vm.Model);
            vm.Load(CaseFile.Read(File.ReadAllText(file)));
            if (CaseFile.Write(vm.Model) != File.ReadAllText(file)) throw new InvalidDataException(file);
            File.Delete(file);
            Console.WriteLine("Review complete");
        }
        catch (Exception e) { Console.Error.WriteLine(e); Environment.ExitCode = 1; }
        Close();
    }
}
