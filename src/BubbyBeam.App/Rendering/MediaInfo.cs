using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BubbyBeam.App.Services;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace BubbyBeam.App.Rendering;

/// <summary>Video metadata and editor thumbnails via the Windows shell (no decoding of the whole file).</summary>
public static class MediaInfo
{
    /// <summary>Video frame size; (0,0) if it cannot be read (then 16:9 is assumed).</summary>
    public static (int W, int H) VideoSize(string path)
    {
        // Primary: Media Foundation reads the size from the file itself (works for any path length).
        try
        {
            MediaFoundationRuntime.Ensure();
            using var reader = Vortice.MediaFoundation.MediaFactory.MFCreateSourceReaderFromURL(VideoSource.FileUrl(path), null);
            using var type = reader.GetCurrentMediaType(unchecked((int)0xFFFFFFFC) /* MF_SOURCE_READER_FIRST_VIDEO_STREAM */);
            Vortice.MediaFoundation.MediaFactory.MFGetAttributeSize(type, Vortice.MediaFoundation.MediaTypeAttributeKeys.FrameSize, out uint w, out uint h).CheckError();
            if (w > 0 && h > 0) return ((int)w, (int)h);
        }
        catch (Exception ex) when (ex is SharpGen.Runtime.SharpGenException or COMException or IOException)
        {
            Log.Warn($"Media Foundation could not read the video size of {path}: {ex.Message}");
        }
        // Fallback: the Windows shell's video properties (also knows about rotation metadata).
        try
        {
            var t = Task.Run(async () =>
            {
                var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
                var props = await file.Properties.GetVideoPropertiesAsync();
                bool rotated = props.Orientation is VideoOrientation.Rotate90 or VideoOrientation.Rotate270;
                return rotated ? ((int)props.Height, (int)props.Width) : ((int)props.Width, (int)props.Height);
            });
            return t.Wait(TimeSpan.FromSeconds(4)) ? t.Result : (0, 0);
        }
        catch (Exception ex) when (ex is AggregateException or IOException or UnauthorizedAccessException or COMException)
        {
            Log.Warn($"Could not read video size of {path}: {ex.Message}");
            return (0, 0);
        }
    }

    /// <summary>Still frame for the editor (the same thumbnail Explorer shows). Null if unavailable.</summary>
    public static BitmapSource? VideoThumbnail(string path)
    {
        try
        {
            var t = Task.Run(async () =>
            {
                var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
                using var thumb = await file.GetThumbnailAsync(ThumbnailMode.VideosView, 512, ThumbnailOptions.UseCurrentScale);
                using var s = thumb.AsStreamForRead();
                var ms = new MemoryStream();
                await s.CopyToAsync(ms);
                return ms;
            });
            if (!t.Wait(TimeSpan.FromSeconds(4))) return null;
            using var mem = t.Result;
            mem.Position = 0;
            var dec = BitmapDecoder.Create(mem, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var frame = dec.Frames[0];
            frame.Freeze();
            return frame;
        }
        catch (Exception ex) when (ex is AggregateException or IOException or UnauthorizedAccessException or COMException or NotSupportedException or FileFormatException)
        {
            return null;
        }
    }

    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out Native.Win32.RECT r);

    /// <summary>Snapshot of a window for the editor/picker (PrintWindow, full content). Null if it can't be taken.</summary>
    public static BitmapSource? WindowSnapshot(IntPtr hwnd, int maxWidth = 480)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return null;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0 || w > 8000 || h > 8000) return null;
        try
        {
            using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                var hdc = g.GetHdc();
                try { PrintWindow(hwnd, hdc, 2 /* PW_RENDERFULLCONTENT */); }
                finally { g.ReleaseHdc(hdc); }
            }
            var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            BitmapSource src;
            try { src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, data.Scan0, data.Stride * h, data.Stride); }
            finally { bmp.UnlockBits(data); }
            if (w > maxWidth) src = new TransformedBitmap(src, new ScaleTransform((double)maxWidth / w, (double)maxWidth / w));
            src.Freeze();
            return src;
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or InvalidOperationException)
        {
            return null;
        }
    }
}
