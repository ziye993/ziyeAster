using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using ZiyeAster.Shared;

namespace ZiyeAster.Panel;

/// <summary>
/// Watches WM_INPUT to identify which physical keyboard/mouse is being used.
/// </summary>
internal sealed class RawInputActivityMonitor : IDisposable
{
    private const int WmInput = 0x00FF;
    private const int RidInput = 0x10000003;
    private const int RidiDeviceName = 0x20000007;
    private const int RidevInputSink = 0x00000100;
    private const ushort HidUsagePageGeneric = 0x01;
    private const ushort HidUsageKeyboard = 0x06;
    private const ushort HidUsageMouse = 0x02;

    private readonly Dictionary<nint, string> _nameCache = new();
    private HwndSource? _source;
    private bool _disposed;

    public event Action<string>? DeviceActivity;

    public void Attach(Window window)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var helper = new WindowInteropHelper(window);
        helper.EnsureHandle();
        _source = HwndSource.FromHwnd(helper.Handle)
                  ?? throw new InvalidOperationException("无法获取窗口句柄以注册 Raw Input。");
        _source.AddHook(WndProc);
        Register(helper.Handle);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_source is not null)
        {
            _source.RemoveHook(WndProc);
            _source = null;
        }

        _nameCache.Clear();
    }

    private void Register(IntPtr hwnd)
    {
        var devices = new RAWINPUTDEVICE[2];
        devices[0] = new RAWINPUTDEVICE
        {
            usUsagePage = HidUsagePageGeneric,
            usUsage = HidUsageKeyboard,
            dwFlags = RidevInputSink,
            hwndTarget = hwnd
        };
        devices[1] = new RAWINPUTDEVICE
        {
            usUsagePage = HidUsagePageGeneric,
            usUsage = HidUsageMouse,
            dwFlags = RidevInputSink,
            hwndTarget = hwnd
        };

        if (!RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
        {
            throw new InvalidOperationException($"RegisterRawInputDevices 失败：{Marshal.GetLastWin32Error()}");
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmInput)
        {
            return IntPtr.Zero;
        }

        try
        {
            var headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
            uint size = 0;
            _ = GetRawInputData(lParam, RidInput, IntPtr.Zero, ref size, headerSize);
            if (size == 0)
            {
                return IntPtr.Zero;
            }

            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                var copied = GetRawInputData(lParam, RidInput, buffer, ref size, headerSize);
                if (copied == unchecked((uint)-1) || copied == 0)
                {
                    return IntPtr.Zero;
                }

                var header = Marshal.PtrToStructure<RAWINPUTHEADER>(buffer);
                if (header.hDevice == IntPtr.Zero)
                {
                    return IntPtr.Zero;
                }

                if (!_nameCache.TryGetValue(header.hDevice, out var normalized))
                {
                    var name = GetDeviceName(header.hDevice);
                    normalized = HardwareEnumerator.NormalizeRawInputDeviceName(name) ?? "";
                    if (normalized.Length > 0)
                    {
                        _nameCache[header.hDevice] = normalized;
                    }
                }

                if (normalized.Length > 0)
                {
                    DeviceActivity?.Invoke(normalized);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            // ignore malformed input packets
        }

        return IntPtr.Zero;
    }

    private static string? GetDeviceName(IntPtr hDevice)
    {
        // RIDI_DEVICENAME: pcbSize is character count (including null).
        uint chars = 0;
        _ = GetRawInputDeviceInfo(hDevice, RidiDeviceName, IntPtr.Zero, ref chars);
        if (chars == 0)
        {
            return null;
        }

        var buffer = Marshal.AllocHGlobal((int)chars * sizeof(char));
        try
        {
            var result = GetRawInputDeviceInfo(hDevice, RidiDeviceName, buffer, ref chars);
            if (result < 0)
            {
                return null;
            }

            return Marshal.PtrToStringUni(buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public int dwFlags;
        public IntPtr hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER
    {
        public int dwType;
        public int dwSize;
        public IntPtr hDevice;
        public IntPtr wParam;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(
        [In] RAWINPUTDEVICE[] pRawInputDevices,
        uint uiNumDevices,
        uint cbSize);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(
        IntPtr hRawInput,
        uint uiCommand,
        IntPtr pData,
        ref uint pcbSize,
        uint cbSizeHeader);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetRawInputDeviceInfo(
        IntPtr hDevice,
        uint uiCommand,
        IntPtr pData,
        ref uint pcbSize);
}
