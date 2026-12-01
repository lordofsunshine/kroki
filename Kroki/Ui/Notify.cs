using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Kroki.Ui;

public static class Notify
{
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint NIF_INFO = 0x00000010;
    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIIF_NOSOUND = 0x00000010;
    private const uint NIIF_RESPECT_QUIET_TIME = 0x00000080;
    private const uint CallbackMessage = 0x8000 + 21;
    private const int WmLeftButtonUp = 0x0202;
    private const int NinBalloonUserClick = 0x0400 + 5;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct IconData
    {
        public int Size;
        public IntPtr Window;
        public uint Id;
        public uint Flags;
        public uint Callback;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Item;
        public IntPtr BalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Shell_NotifyIcon(uint message, ref IconData data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, IntPtr[] large, IntPtr[] small, uint count);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr icon);

    private static HwndSource? _source;
    private static IntPtr _icon;
    private static bool _added;

    public static void Start()
    {
        if (_source != null)
            return;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
            return;
        if (!dispatcher.CheckAccess())
        {
            dispatcher.Invoke(Start);
            return;
        }

        try
        {
            var parameters = new HwndSourceParameters("KROKI")
            {
                WindowStyle = 0,
                Width = 0,
                Height = 0,
                PositionX = -32000,
                PositionY = -32000
            };
            _source = new HwndSource(parameters);
            _source.AddHook(Hook);
            _icon = LoadIcon();

            var data = NewData();
            data.Flags = NIF_MESSAGE | NIF_TIP | (_icon == IntPtr.Zero ? 0 : NIF_ICON);
            data.Callback = CallbackMessage;
            data.Icon = _icon;
            data.Tip = "KROKI";
            _added = Shell_NotifyIcon(NIM_ADD, ref data);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Notification service unavailable: {0}", ex.Message);
            _added = false;
        }
    }

    public static void Show(string title, string text)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
            return;
        if (!dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action(() => Show(title, text)));
            return;
        }

        if (_source == null)
            Start();
        if (_source == null)
            return;
        if (!_added)
            return;

        var data = NewData();
        data.Flags = NIF_INFO;
        data.Info = Compose(text, 230);
        data.InfoTitle = Compose(title, 60);
        data.InfoFlags = NIIF_NOSOUND | NIIF_RESPECT_QUIET_TIME;
        data.Timeout = 10000;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    public static void Stop()
    {
        if (_source == null)
            return;
        if (Application.Current is { } app && !app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.Invoke(Stop);
            return;
        }

        var data = NewData();
        if (_added)
            Shell_NotifyIcon(NIM_DELETE, ref data);
        _added = false;
        if (_icon != IntPtr.Zero)
        {
            DestroyIcon(_icon);
            _icon = IntPtr.Zero;
        }
        _source.RemoveHook(Hook);
        _source.Dispose();
        _source = null;
    }

    private static IconData NewData() => new()
    {
        Size = Marshal.SizeOf<IconData>(),
        Window = _source?.Handle ?? IntPtr.Zero,
        Id = 1,
        Tip = "",
        Info = "",
        InfoTitle = ""
    };

    private static IntPtr LoadIcon()
    {
        try
        {
            var path = Environment.ProcessPath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return IntPtr.Zero;
            var large = new IntPtr[1];
            var small = new IntPtr[1];
            if (ExtractIconEx(path, 0, large, small, 1) == 0)
                return IntPtr.Zero;
            if (small[0] != IntPtr.Zero)
            {
                if (large[0] != IntPtr.Zero)
                    DestroyIcon(large[0]);
                return small[0];
            }
            return large[0];
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Notification icon unavailable: {0}", ex.Message);
            return IntPtr.Zero;
        }
    }

    private static string Compose(string text, int limit)
    {
        var builder = new System.Text.StringBuilder(text?.Length ?? 0);
        bool space = false;
        foreach (char symbol in text ?? "")
        {
            if (char.IsWhiteSpace(symbol))
            {
                space = builder.Length > 0;
                continue;
            }
            if (space)
            {
                builder.Append(' ');
                space = false;
            }
            builder.Append(symbol);
        }

        string value = builder.ToString();
        return value.Length <= limit ? value : value[..(limit - 1)] + "…";
    }

    private static IntPtr Hook(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != (int)CallbackMessage)
            return IntPtr.Zero;
        handled = true;
        int kind = (int)(lParam.ToInt64() & 0xFFFF);
        if (kind is WmLeftButtonUp or NinBalloonUserClick)
            Activate();
        return IntPtr.Zero;
    }

    private static void Activate()
    {
        var window = Application.Current?.MainWindow;
        if (window == null)
            return;
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Show();
        window.Activate();
    }
}
