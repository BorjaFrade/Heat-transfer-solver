using Avalonia.Platform.Storage;
using SkiaSharp;

namespace HeatEditor.App;

/// Buttons and MP4 export shared by the main window and the solid window.
static class Film
{
    const int Fps = 30;
    /// Lengths on offer, in seconds.
    public static readonly int[] Lengths = [5, 10, 20, 40];

    public static Button IconButton(string key, string path, Action action)
    {
        var b = Btn(L(key), action, new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(path), Width = 24, Height = 24, Stroke = Fg, StrokeThickness = 1.8, Fill = Brushes.Transparent
        });
        b.Name = key; b.Padding = new(5); b.Width = b.Height = 36; b.Background = Brushes.Transparent;
        return b;
    }
    public static Button CameraButton(Action action) =>
        IconButton("screenshot", "M3,7 H7 L9,4 H15 L17,7 H21 V20 H3 Z M16,13 A4,4 0 1 1 8,13 A4,4 0 1 1 16,13", action);
    /// Offers the lengths of the video in seconds.
    public static Button VideoButton(Action<int> export)
    {
        var button = IconButton("video", "M3,6 H15 V18 H3 Z M15,10 L21,6 V18 L15,14", () => { });
        var menu = new MenuFlyout();
        foreach (int seconds in Lengths)
        {
            string text = string.Format(L("videoLength"), seconds);
            var item = Named(new MenuItem { Header = text }, text);
            item.Click += (_, _) => export(seconds);
            menu.Items.Add(item);
        }
        button.Flyout = menu;
        return button;
    }

    /// Asks for a file and fills it with what `record` writes. False if cancelled.
    public static async Task<bool> Save(TopLevel window, string name, Func<string, Task<bool>> record)
    {
        string temporary = Path.Combine(Path.GetTempPath(), $"heatsim-{Guid.NewGuid():N}.mp4");
        try
        {
            using var file = await window.StorageProvider.SaveFilePickerAsync(new()
            {
                Title = L("videoTitle"), SuggestedFileName = name + ".mp4", DefaultExtension = "mp4",
                FileTypeChoices = [new("MP4") { Patterns = ["*.mp4"], AppleUniformTypeIdentifiers = ["public.mpeg-4"], MimeTypes = ["video/mp4"] }]
            });
            if (file == null || !await record(temporary)) return false;
            await using var source = File.OpenRead(temporary);
            await using var stream = await file.OpenWriteAsync();
            if (stream.CanSeek) stream.SetLength(0);
            await source.CopyToAsync(stream);
            return true;
        }
        finally { try { File.Delete(temporary); } catch (IOException) { } }
    }

    /// Plays a run from time zero to `end`. The window shows each picture
    /// while it is written. False if cancelled.
    public static async Task<bool> Write(string path, int seconds, double end, Action<double> show, Func<SKBitmap> picture, Action<string> report, CancellationToken cancel)
    {
        // The last second stays on the final field.
        int moving = seconds * Fps, total = moving + Fps;
        VideoFile? video = null;
        try
        {
            for (int i = 0; i < total; i++)
            {
                if (cancel.IsCancellationRequested) return false;
                if (i < moving) show(end * i / (moving - 1));
                using var image = picture();
                video ??= new(path, image.Width, image.Height, Fps);
                int red = image.ColorType == SKColorType.Rgba8888 ? 0 : 2;
                await Task.Run(() => video.Add(image.GetPixels(), image.ByteCount, red));
                report(string.Format(L("recording"), 100 * (i + 1) / total));
                // Let the window repaint and take a click on Cancel.
                await Task.Delay(1);
            }
            await Task.Run(video!.Finish);
            return true;
        }
        finally { video?.Dispose(); }
    }
}
