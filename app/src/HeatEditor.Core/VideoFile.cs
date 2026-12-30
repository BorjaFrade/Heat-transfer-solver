using System.Runtime.InteropServices;
using System.Text;

namespace HeatEditor.Core;

/// Writes an H.264 video to an MP4 file. Disposing it before Finish leaves an
/// incomplete file for the caller to delete.
public sealed class VideoFile : IDisposable
{
    const string Library = "heat_solver_rs";
    [DllImport(Library)] static extern IntPtr hs_video_open(byte[] path, nuint length, nuint width, nuint height, uint fps);
    [DllImport(Library)][return: MarshalAs(UnmanagedType.I1)] static extern bool hs_video_add(IntPtr video, IntPtr pixels, nuint length, nuint red);
    [DllImport(Library)][return: MarshalAs(UnmanagedType.I1)] static extern bool hs_video_close(IntPtr video, [MarshalAs(UnmanagedType.I1)] bool keep);
    IntPtr handle;

    /// Width and height are even numbers of pixels.
    public VideoFile(string path, int width, int height, int fps)
    {
        var name = Encoding.UTF8.GetBytes(path);
        handle = hs_video_open(name, (nuint)name.Length, (nuint)width, (nuint)height, (uint)fps);
        if (handle == IntPtr.Zero) throw new IOException("The video could not be created.");
    }
    /// Pixels of four bytes without padding between rows. `red` is the place of the red byte, 0 or 2.
    public void Add(IntPtr pixels, long length, int red)
    {
        if (!hs_video_add(handle, pixels, (nuint)length, (nuint)red)) throw new IOException("A video frame could not be written.");
    }
    public void Finish()
    {
        var open = handle; handle = IntPtr.Zero;
        if (!hs_video_close(open, true)) throw new IOException("The video could not be completed.");
    }
    public void Dispose()
    {
        if (handle != IntPtr.Zero) hs_video_close(handle, false);
        handle = IntPtr.Zero;
    }
}
