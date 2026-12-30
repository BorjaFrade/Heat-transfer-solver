using Avalonia.Layout;

namespace HeatEditor.App;

public partial class EditorWindow
{
    CancellationTokenSource? recording;

    async Task ExportVideo(int seconds)
    {
        try
        {
            if (!vm.CanRewind) { await Message(L("videoTitle"), L("videoFirst")); return; }
            vm.Pause();
            await Film.Save(this, "HeatSim", path => Record(path, seconds));
        }
        catch (Exception e) { await Report(e); }
    }

    async Task<bool> Record(string path, int seconds)
    {
        if (recording != null) return false;
        using var stopping = recording = new CancellationTokenSource();
        double shown = vm.Frame!.Time;
        bool resizable = CanResize;
        try
        {
            CanResize = stage.IsHitTestVisible = footer.IsHitTestVisible = false;
            Present(true);
            var progress = Label("", 15, true);
            var row = Row(16);
            row.HorizontalAlignment = HorizontalAlignment.Center;
            row.Children.Add(progress); row.Children.Add(Btn(L("cancel"), stopping.Cancel));
            header.Content = row;
            // Full HD at most, since larger videos do not play everywhere.
            double scale = Math.Clamp(1920 / Bounds.Width, .5, 2);
            return await Film.Write(path, seconds, vm.End, time => { vm.Show(time, false); UpdateFrame(); },
                () => RenderView(scale), text => progress.Text = text, stopping.Token);
        }
        finally
        {
            recording = null;
            CanResize = resizable; stage.IsHitTestVisible = footer.IsHitTestVisible = true;
            vm.Show(shown, true);
            Present(false);
        }
    }
}
