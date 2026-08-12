using System.Runtime.InteropServices;
using System.Text;

namespace ZiyeAster.Shared;

public sealed record InputDeviceInfo(
    string InstanceId,
    string FriendlyName,
    DeviceKind Kind,
    string? HardwareIds);

public sealed record DisplayInfo(
    string DeviceName,
    string FriendlyName,
    bool IsPrimary,
    int X,
    int Y,
    int Width,
    int Height);

public static class HardwareEnumerator
{
    private static readonly Guid GuidDevClassKeyboard = new("4d36e96b-e325-11ce-bfc1-08002be10318");
    private static readonly Guid GuidDevClassMouse = new("4d36e96f-e325-11ce-bfc1-08002be10318");

    public static IReadOnlyList<InputDeviceInfo> ListKeyboardsAndMice() =>
        ListAssignableDevices(includeAudio: false);

    public static IReadOnlyList<InputDeviceInfo> ListAssignableDevices(bool includeAudio = true)
    {
        var list = new List<InputDeviceInfo>();
        list.AddRange(EnumerateClass(GuidDevClassKeyboard, DeviceKind.Keyboard));
        list.AddRange(EnumerateClass(GuidDevClassMouse, DeviceKind.Mouse));
        if (includeAudio)
        {
            list.AddRange(EnumerateAudioEndpoints());
        }

        return list
            .Where(x => !string.IsNullOrWhiteSpace(x.InstanceId))
            .GroupBy(x => x.InstanceId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(x => x.Kind)
            .ThenBy(x => x.FriendlyName)
            .ToList();
    }

    public static IReadOnlyList<DisplayInfo> ListDisplays()
    {
        var results = new List<DisplayInfo>();
        var device = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        uint i = 0;
        while (EnumDisplayDevices(null, i, ref device, 0))
        {
            if ((device.StateFlags & DisplayDeviceActive) != 0)
            {
                var dm = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
                if (EnumDisplaySettings(device.DeviceName, EnumCurrentSettings, ref dm))
                {
                    var isPrimary = (device.StateFlags & DisplayDevicePrimaryDevice) != 0;
                    results.Add(new DisplayInfo(
                        device.DeviceName,
                        string.IsNullOrWhiteSpace(device.DeviceString) ? device.DeviceName : device.DeviceString,
                        isPrimary,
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

    /// <summary>
    /// Convert Raw Input device name (\\?\HID#...#{guid}) to SetupAPI-style instance id (HID\...).
    /// </summary>
    public static string? NormalizeRawInputDeviceName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return null;
        }

        var s = rawName.Trim();
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            s = s[4..];
        }
        else if (s.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            s = s[4..];
        }

        var brace = s.IndexOf('{');
        if (brace > 0)
        {
            s = s[..brace].TrimEnd('#', '\\');
        }

        return s.Replace('#', '\\');
    }

    public static bool InstanceIdsMatch(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
        {
            return false;
        }

        return a.Equals(b, StringComparison.OrdinalIgnoreCase)
               || a.StartsWith(b, StringComparison.OrdinalIgnoreCase)
               || b.StartsWith(a, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<InputDeviceInfo> EnumerateAudioEndpoints()
    {
        // Audio endpoints live under SWD\MMDEVAPI\... Class-GUID enumeration alone
        // often returns empty; enumerator + DIGCF_ALLCLASSES is reliable.
        foreach (var d in EnumerateByEnumerator("SWD\\MMDEVAPI", DeviceKind.Unknown))
        {
            var kind = InferAudioKind(d.InstanceId);
            if (kind == DeviceKind.Unknown)
            {
                continue;
            }

            yield return d with { Kind = kind };
        }
    }

    private static DeviceKind InferAudioKind(string instanceId)
    {
        // SWD\MMDEVAPI\{0.0.0.00000000}.{guid} = render, {0.0.1...} = capture
        if (instanceId.Contains("{0.0.0.", StringComparison.OrdinalIgnoreCase))
        {
            return DeviceKind.AudioOut;
        }

        if (instanceId.Contains("{0.0.1.", StringComparison.OrdinalIgnoreCase))
        {
            return DeviceKind.AudioIn;
        }

        return DeviceKind.Unknown;
    }

    private static IEnumerable<InputDeviceInfo> EnumerateClass(Guid classGuid, DeviceKind kind)
    {
        var guid = classGuid;
        var devInfo = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DigcfPresent);
        return EnumerateDeviceInfoSet(devInfo, kind);
    }

    private static IEnumerable<InputDeviceInfo> EnumerateByEnumerator(string enumerator, DeviceKind kind)
    {
        var devInfo = SetupDiGetClassDevsByEnumerator(IntPtr.Zero, enumerator, IntPtr.Zero, DigcfPresent | DigcfAllClasses);
        return EnumerateDeviceInfoSet(devInfo, kind);
    }

    private static IEnumerable<InputDeviceInfo> EnumerateDeviceInfoSet(IntPtr devInfo, DeviceKind kind)
    {
        if (devInfo == IntPtr.Zero || devInfo == new IntPtr(-1))
        {
            yield break;
        }

        try
        {
            var data = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
            for (uint index = 0; SetupDiEnumDeviceInfo(devInfo, index, ref data); index++)
            {
                var instanceId = GetDeviceInstanceId(devInfo, ref data);
                if (string.IsNullOrWhiteSpace(instanceId))
                {
                    continue;
                }

                var name = GetDevicePropertyString(devInfo, ref data, SpdrpFriendlyName)
                           ?? GetDevicePropertyString(devInfo, ref data, SpdrpDevdesc)
                           ?? instanceId;
                var hwids = GetDevicePropertyMultiString(devInfo, ref data, SpdrpHardwareid);
                yield return new InputDeviceInfo(instanceId, name, kind, hwids);
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfo);
        }
    }

    private static string? GetDeviceInstanceId(IntPtr devInfo, ref SP_DEVINFO_DATA data)
    {
        var sb = new StringBuilder(512);
        if (!SetupDiGetDeviceInstanceId(devInfo, ref data, sb, sb.Capacity, out _))
        {
            return null;
        }

        return sb.ToString();
    }

    private static string? GetDevicePropertyString(IntPtr devInfo, ref SP_DEVINFO_DATA data, uint prop)
    {
        var required = 0;
        SetupDiGetDeviceRegistryProperty(devInfo, ref data, prop, out _, null, 0, ref required);
        if (required <= 0)
        {
            return null;
        }

        var buffer = new byte[required];
        if (!SetupDiGetDeviceRegistryProperty(devInfo, ref data, prop, out _, buffer, buffer.Length, ref required))
        {
            return null;
        }

        return Encoding.Unicode.GetString(buffer).TrimEnd('\0');
    }

    private static string? GetDevicePropertyMultiString(IntPtr devInfo, ref SP_DEVINFO_DATA data, uint prop)
    {
        var text = GetDevicePropertyString(devInfo, ref data, prop);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return string.Join(";", text.Split('\0', StringSplitOptions.RemoveEmptyEntries));
    }

    private const int EnumCurrentSettings = -1;
    private const int DisplayDeviceActive = 0x1;
    private const int DisplayDevicePrimaryDevice = 0x4;
    private const uint DigcfPresent = 0x2;
    private const uint DigcfAllClasses = 0x4;
    private const uint SpdrpDevdesc = 0x00000000;
    private const uint SpdrpHardwareid = 0x00000001;
    private const uint SpdrpFriendlyName = 0x0000000C;

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetClassDevsW")]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetClassDevsW")]
    private static extern IntPtr SetupDiGetClassDevsByEnumerator(IntPtr classGuid, string enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex, ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInstanceId(
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        StringBuilder deviceInstanceId,
        int deviceInstanceIdSize,
        out int requiredSize);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceRegistryProperty(
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        uint property,
        out uint propertyRegDataType,
        byte[]? propertyBuffer,
        int propertyBufferSize,
        ref int requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public int cbSize;
        public Guid ClassGuid;
        public int DevInst;
        public IntPtr Reserved;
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
