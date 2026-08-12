using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ZiyeAster.DisplayHost;

/// <summary>
/// Launches mstsc and pins the RDP window fullscreen onto the seat-2 monitor.
/// Runs in the console (seat 1) session so the physical secondary display shows seat 2.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var rdpFile = GetArg(args, "--rdp") ?? "";
        var display = GetArg(args, "--display") ?? "";
        if (string.IsNullOrWhiteSpace(rdpFile) || !File.Exists(rdpFile))
        {
            MessageBox.Show("缺少 --rdp 文件。", "ZiyeAster DisplayHost", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        var monitor = ResolveMonitor(display);
        if (monitor is null)
        {
            MessageBox.Show($"找不到显示器：{display}", "ZiyeAster DisplayHost", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 2;
        }

        PatchRdpGeometry(rdpFile, monitor.Value);

        var mstsc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "mstsc.exe");
        Process? proc;
        try
        {
            proc = Process.Start(new ProcessStartInfo
            {
                FileName = mstsc,
                Arguments = $"\"{rdpFile}\"",
                UseShellExecute = false
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"启动 mstsc 失败：{ex.Message}", "ZiyeAster DisplayHost", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 3;
        }

        if (proc is null)
        {
            return 3;
        }

        Application.EnableVisualStyles();
        var ctx = new ApplicationContext();
        var timer = new System.Windows.Forms.Timer { Interval = 500 };
        var pinned = 0;
        var lastPin = DateTime.MinValue;

        timer.Tick += (_, _) =>
        {
            if (proc.HasExited)
            {
                timer.Stop();
                Application.Exit();
                return;
            }

            var hwnd = FindRdpWindow(proc.Id);
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            if (pinned < 40 || (DateTime.UtcNow - lastPin).TotalSeconds > 2)
            {
                PinFullscreen(hwnd, monitor.Value);
                pinned++;
                lastPin = DateTime.UtcNow;
            }
        };
        timer.Start();
        Application.Run(ctx);

        try
        {
            if (!proc.HasExited)
            {
                proc.CloseMainWindow();
                if (!proc.WaitForExit(1500))
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
        }
        catch
        {
            // ignore
        }

        return 0;
    }

    private static string? GetArg(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private static MonitorRect? ResolveMonitor(string displayDeviceName)
    {
        var displays = ListDisplays();
        DisplayRow? match = null;
        if (!string.IsNullOrWhiteSpace(displayDeviceName))
        {
            match = displays.FirstOrDefault(d =>
                d.DeviceName.Equals(displayDeviceName, StringComparison.OrdinalIgnoreCase));
        }

        match ??= displays.FirstOrDefault(d => !d.IsPrimary) ?? displays.FirstOrDefault();
        if (match is null)
        {
            return null;
        }

        return new MonitorRect(match.X, match.Y, match.Width, match.Height, match.DeviceName);
    }

    private static List<DisplayRow> ListDisplays()
    {
        var results = new List<DisplayRow>();
        var device = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        uint i = 0;
        while (EnumDisplayDevices(null, i, ref device, 0))
        {
            if ((device.StateFlags & 0x1) != 0)
            {
                var dm = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
                if (EnumDisplaySettings(device.DeviceName, -1, ref dm))
                {
                    results.Add(new DisplayRow(
                        device.DeviceName,
                        (device.StateFlags & 0x4) != 0,
                        dm.dmPositionX,
                        dm.dmPositionY,
                        (int)dm.dmPelsWidth,
                        (int)dm.dmPelsHeight));
                }
            }

            i++;
            device = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        }

        return results;
    }

    private static void PatchRdpGeometry(string rdpFile, MonitorRect monitor)
    {
        var lines = File.ReadAllLines(rdpFile, Encoding.Unicode).ToList();
        void Set(string key, string value)
        {
            var prefix = key + ":";
            var idx = lines.FindIndex(l => l.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                lines[idx] = value;
            }
            else
            {
                lines.Add(value);
            }
        }

        Set("screen mode id", "screen mode id:i:1");
        Set("desktopwidth", $"desktopwidth:i:{monitor.Width}");
        Set("desktopheight", $"desktopheight:i:{monitor.Height}");
        Set("winposstr",
            $"winposstr:s:0,1,{monitor.X},{monitor.Y},{monitor.X + monitor.Width},{monitor.Y + monitor.Height}");
        Set("use multimon", "use multimon:i:0");
        Set("span monitors", "span monitors:i:0");
        File.WriteAllText(rdpFile, string.Join("\r\n", lines) + "\r\n", Encoding.Unicode);
    }

    private static IntPtr FindRdpWindow(int pid)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var windowPid);
            if (windowPid != (uint)pid || !IsWindowVisible(hwnd))
            {
                return true;
            }

            var sb = new StringBuilder(512);
            _ = GetWindowText(hwnd, sb, sb.Capacity);
            var title = sb.ToString();
            if (title.Contains("远程桌面", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("Remote Desktop", StringComparison.OrdinalIgnoreCase))
            {
                GetWindowRect(hwnd, out var rc);
                if (rc.Right - rc.Left > 200 && rc.Bottom - rc.Top > 200)
                {
                    found = hwnd;
                    return false;
                }
            }

            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static void PinFullscreen(IntPtr hwnd, MonitorRect monitor)
    {
        var style = GetWindowLong(hwnd, GwlStyle);
        style &= ~(WsCaption | WsThickFrame | WsMinimizeBox | WsMaximizeBox | WsSysMenu);
        style |= WsPopup;
        _ = SetWindowLong(hwnd, GwlStyle, style);

        var ex = GetWindowLong(hwnd, GwlExStyle);
        ex &= ~(WsExDlgModalFrame | WsExClientEdge | WsExStaticEdge);
        _ = SetWindowLong(hwnd, GwlExStyle, ex);

        _ = SetWindowPos(
            hwnd,
            HWND_TOP,
            monitor.X,
            monitor.Y,
            monitor.Width,
            monitor.Height,
            SwpShowWindow | SwpFrameChanged);
    }

    private readonly record struct MonitorRect(int X, int Y, int Width, int Height, string DeviceName);
    private sealed record DisplayRow(string DeviceName, bool IsPrimary, int X, int Y, int Width, int Height);

    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const int WsCaption = 0x00C00000;
    private const int WsThickFrame = 0x00040000;
    private const int WsMinimizeBox = 0x00020000;
    private const int WsMaximizeBox = 0x00010000;
    private const int WsSysMenu = 0x00080000;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExDlgModalFrame = 0x00000001;
    private const int WsExClientEdge = 0x00000200;
    private const int WsExStaticEdge = 0x00020000;
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpFrameChanged = 0x0020;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
    }
}
