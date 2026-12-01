using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using Imaging = System.Windows.Interop.Imaging;

namespace Kroki.Vision;

public sealed record DisplayInfo(string DeviceName, string Label, int X, int Y, int Width, int Height, bool Primary)
{
    public override string ToString() => Label;
}

public static class ScreenGrab
{
    private const uint SourceCopy = 0x00CC0020;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfoEx
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Device;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr deviceContext, ref NativeRect rect, IntPtr data);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int ReleaseDC(IntPtr window, IntPtr deviceContext);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumDisplayMonitors(IntPtr deviceContext, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr deviceContext, int width, int height);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr deviceContext, IntPtr obj);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool BitBlt(IntPtr destination, int x, int y, int width, int height,
        IntPtr source, int sourceX, int sourceY, uint operation);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteDC(IntPtr deviceContext);

    public static IReadOnlyList<DisplayInfo> GetMonitors()
    {
        var monitors = new List<DisplayInfo>();
        MonitorEnumProc callback = (IntPtr handle, IntPtr deviceContext, ref NativeRect rect, IntPtr data) =>
        {
            var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>(), Device = "" };
            if (!GetMonitorInfo(handle, ref info))
                return true;

            int width = info.Monitor.Right - info.Monitor.Left;
            int height = info.Monitor.Bottom - info.Monitor.Top;
            if (width <= 0 || height <= 0)
                return true;

            bool primary = (info.Flags & 1) != 0;
            string label = info.Device + " · " + width + " × " + height + (primary ? " · " + L.T("основной", "primary") : "");
            monitors.Add(new DisplayInfo(info.Device, label, info.Monitor.Left, info.Monitor.Top, width, height, primary));
            return true;
        };

        if (!EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        return monitors.OrderByDescending(monitor => monitor.Primary).ThenBy(monitor => monitor.DeviceName).ToList();
    }

    public static BitmapSource Capture(DisplayInfo monitor)
    {
        if (monitor.Width <= 0 || monitor.Height <= 0 || (long)monitor.Width * monitor.Height > 60_000_000)
            throw new ArgumentOutOfRangeException(nameof(monitor), "display dimensions are invalid or too large");

        IntPtr screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error());

        IntPtr memory = IntPtr.Zero;
        IntPtr bitmap = IntPtr.Zero;
        IntPtr previous = IntPtr.Zero;
        try
        {
            memory = CreateCompatibleDC(screen);
            if (memory == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            bitmap = CreateCompatibleBitmap(screen, monitor.Width, monitor.Height);
            if (bitmap == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            previous = SelectObject(memory, bitmap);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            if (!BitBlt(memory, 0, 0, monitor.Width, monitor.Height, screen, monitor.X, monitor.Y, SourceCopy))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var source = Imaging.CreateBitmapSourceFromHBitmap(
                bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            if (previous != IntPtr.Zero && previous != new IntPtr(-1) && memory != IntPtr.Zero)
                SelectObject(memory, previous);
            if (bitmap != IntPtr.Zero)
                DeleteObject(bitmap);
            if (memory != IntPtr.Zero)
                DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    public static string Save(BitmapSource source, string folder)
    {
        Directory.CreateDirectory(folder);
        var name = "screen-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..8] + ".png";
        var path = Path.Combine(folder, name);
        var temporary = path + ".tmp";
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
            {
                encoder.Save(stream);
                stream.Flush(true);
            }
            File.Move(temporary, path, false);
            return path;
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Kroki");
}
