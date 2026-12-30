using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace HeatEditor.App;

public partial class EditorWindow
{
    const string VideoIcon = "M3,6 H15 V18 H3 Z M15,10 L21,6 V18 L15,14";
    const int VideoFps = 30;
    CancellationTokenSource? recording;

    Button VideoButton()
    {
        var button = IconButton("video", VideoIcon, () => { });
        var menu = new MenuFlyout();
        foreach (int seconds in new[] { 5, 10, 20, 40 })
        {
            string text = string.Format(L("videoLength"), seconds);
            var item = Named(new MenuItem { Header = text }, text);
            item.Click += (_, _) => _ = ExportVideo(seconds);
            menu.Items.Add(item);
        }
        button.Flyout = menu;
        return button;
    }

    async Task ExportVideo(int seconds)
    {
        string temporary = Path.Combine(Path.GetTempPath(), $"heatsim-{Guid.NewGuid():N}.mp4");
        try
        {
            if (!vm.CanRewind) { await Message(L("videoTitle"), L("videoFirst")); return; }
            vm.Pause();
            using var file = await StorageProvider.SaveFilePickerAsync(new()
            {
                Title = L("videoTitle"), SuggestedFileName = "HeatSim.mp4", DefaultExtension = "mp4",
                FileTypeChoices = [new("MP4") { Patterns = ["*.mp4"], AppleUniformTypeIdentifiers = ["public.mpeg-4"], MimeTypes = ["video/mp4"] }]
            });
            if (file == null || !await Record(temporary, seconds)) return;
            await using var source = File.OpenRead(temporary);
            await using var stream = await file.OpenWriteAsync();
            if (stream.CanSeek) stream.SetLength(0);
            await source.CopyToAsync(stream);
        }
        catch (Exception e) { await Report(e); }
        finally { try { File.Delete(temporary); } catch (IOException) { } }
    }

    /// Plays the run from time zero to its last instant into a file.
    /// The window shows each picture while it is written. False if cancelled.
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
            // The last second stays on the final field.
            int moving = seconds * VideoFps, total = moving + VideoFps;
            VideoFile? video = null;
            try
            {
                for (int i = 0; i < total; i++)
                {
                    if (stopping.IsCancellationRequested) return false;
                    if (i < moving)
                    {
                        vm.Show(vm.End * i / (moving - 1), false);
                        UpdateFrame();
                    }
                    using var picture = RenderView(scale);
                    video ??= new(path, picture.Width, picture.Height, VideoFps);
                    int red = picture.ColorType == SkiaSharp.SKColorType.Rgba8888 ? 0 : 2;
                    await Task.Run(() => video.Add(picture.GetPixels(), picture.ByteCount, red));
                    progress.Text = string.Format(L("recording"), 100 * (i + 1) / total);
                    // Let the window repaint and take a click on Cancel.
                    await Task.Delay(1);
                }
                await Task.Run(video!.Finish);
                return true;
            }
            finally { video?.Dispose(); }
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
