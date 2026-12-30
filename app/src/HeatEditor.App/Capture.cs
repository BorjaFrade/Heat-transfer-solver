using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using SkiaSharp;

namespace HeatEditor.App;

/// Renders controls to pixels and saves them as PNG or JPG.
static class Snapshots
{
    /// Copies `area` of a control that is on screen, enlarged by `scale`.
    /// The size is even because video needs it.
    public static SKBitmap Render(Control root, Rect area, double scale)
    {
        using var target = new RenderTargetBitmap(new((int)Math.Ceiling(root.Bounds.Width * scale), (int)Math.Ceiling(root.Bounds.Height * scale)), new(96 * scale, 96 * scale));
        target.Render(root);
        int x = (int)Math.Max(0, area.X * scale), y = (int)Math.Max(0, area.Y * scale);
        int w = Math.Min(target.PixelSize.Width - x, (int)(area.Width * scale)) & ~1, h = Math.Min(target.PixelSize.Height - y, (int)(area.Height * scale)) & ~1;
        var bitmap = new SKBitmap(new SKImageInfo(w, h, target.Format == PixelFormat.Rgba8888 ? SKColorType.Rgba8888 : SKColorType.Bgra8888, SKAlphaType.Premul));
        target.CopyPixels(new PixelRect(x, y, w, h), bitmap.GetPixels(), bitmap.ByteCount, bitmap.RowBytes);
        return bitmap;
    }

    public static byte[] Encode(SKBitmap image, bool jpeg)
    {
        using var data = image.Encode(jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 94);
        return data.ToArray();
    }

    /// Asks for a file. Its extension decides the format. False if cancelled.
    public static async Task<bool> Save(TopLevel window, SKBitmap image, string name)
    {
        using var file = await window.StorageProvider.SaveFilePickerAsync(new()
        {
            Title = L("screenshot"), SuggestedFileName = name + ".png", DefaultExtension = "png",
            FileTypeChoices = [new("PNG") { Patterns = ["*.png"], AppleUniformTypeIdentifiers = ["public.png"], MimeTypes = ["image/png"] },
                new("JPG") { Patterns = ["*.jpg", "*.jpeg"], AppleUniformTypeIdentifiers = ["public.jpeg"], MimeTypes = ["image/jpeg"] }]
        });
        if (file == null) return false;
        bool jpeg = Path.GetExtension(file.Name).ToLowerInvariant() is ".jpg" or ".jpeg";
        var bytes = await Task.Run(() => Encode(image, jpeg));
        await using var stream = await file.OpenWriteAsync();
        if (stream.CanSeek) stream.SetLength(0);
        await stream.WriteAsync(bytes);
        return true;
    }
}

public partial class EditorWindow
{
    internal const string CameraIcon = "M3,7 H7 L9,4 H15 L17,7 H21 V20 H3 Z M16,13 A4,4 0 1 1 8,13 A4,4 0 1 1 16,13";

    /// Leaves only the part and the chart, without tools or side panel.
    bool presenting;
    void Present(bool on)
    {
        presenting = on;
        inspector.IsVisible = !on;
        Grid.SetColumnSpan(stage, on ? 2 : 1);
        if (!on) { Refresh(); return; }
        var work = (Grid)stage.Content!;
        foreach (var c in work.Children) c.IsVisible = c == surface;
        if (surface != null) { surface.Centered = true; surface.InvalidateArrange(); }
        if (SliceLabel(vm.Model) is { Length: > 0 } slice)
        {
            var label = Label(slice, 15, true);
            label.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top; label.Margin = new(16, 12);
            work.Children.Add(label);
        }
        UpdateFrame();
    }

    /// Requires Present(true).
    SKBitmap RenderView(double scale)
    {
        var root = (Control)Content!;
        root.UpdateLayout();
        var top = stage.TranslatePoint(default, root)!.Value;
        var end = footer.TranslatePoint(new(footer.Bounds.Width, footer.Bounds.Height), root)!.Value;
        const int margin = 10;
        return Snapshots.Render(root, new(new Point(top.X - margin, top.Y - margin), new Point(end.X + margin, end.Y + margin)), scale);
    }

    SKBitmap TakeScreenshot()
    {
        Present(true);
        try { return RenderView(2); }
        finally { Present(false); }
    }

    Control CaptureControls()
    {
        var row = Row(2);
        row.Children.Add(IconButton("screenshot", CameraIcon, () => _ = Screenshot()));
        row.Children.Add(VideoButton());
        var card = Card(row, 3, 13);
        card.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
        card.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom;
        return card;
    }

    async Task Screenshot()
    {
        try
        {
            // Take it before the dialog, since the simulation may still be running.
            using var image = TakeScreenshot();
            await Snapshots.Save(this, image, "HeatSim");
        }
        catch (Exception e) { await Report(e); }
    }
}
