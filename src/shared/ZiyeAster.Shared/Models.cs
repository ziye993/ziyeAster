namespace ZiyeAster.Shared;

public enum DeviceKind
{
    Unknown = 0,
    Keyboard = 1,
    Mouse = 2,
    AudioOut = 3,
    AudioIn = 4
}

/// <summary>
/// How seat-2 desktop is shown on its assigned monitor.
/// Rdp = existing localhost mstsc DisplayHost path (kept as fallback).
/// GpuDirect = dedicate GPU output to seat-2 session (to be implemented).
/// </summary>
public enum SeatDisplayMode
{
    GpuDirect = 0,
    Rdp = 1
}

public sealed class SeatConfig
{
    public string UserName { get; set; } = "";
    public string DisplayDeviceName { get; set; } = "";
}

public sealed class DeviceAssignment
{
    public string InstanceId { get; set; } = "";
    public string FriendlyName { get; set; } = "";
    public DeviceKind Kind { get; set; } = DeviceKind.Unknown;
    public int SeatId { get; set; } = 1;
}

public sealed class GpuDirectTargetMapEntry
{
    public int SeatId { get; set; }
    public string DisplayDeviceName { get; set; } = "";
    /// <summary>Optional stable EDID hash; empty until populated.</summary>
    public string EdidHash { get; set; } = "";
}

public sealed class GpuDirectConfig
{
    /// <summary>
    /// When true, DisplayBind failure may fall back to RDP DisplayHost.
    /// Default false — never silently switch modes.
    /// </summary>
    public bool AllowFallbackToRdp { get; set; }

    public List<GpuDirectTargetMapEntry> TargetMap { get; set; } = [];
}

public sealed class AppConfig
{
    public SeatConfig Seat1 { get; set; } = new()
    {
        UserName = "ziye993",
        DisplayDeviceName = @"\\.\DISPLAY1"
    };

    public SeatConfig Seat2 { get; set; } = new()
    {
        UserName = "zwd",
        DisplayDeviceName = @"\\.\DISPLAY2"
    };

    public List<DeviceAssignment> Devices { get; set; } = [];
    public bool AutoEnableOnLogon { get; set; }

    /// <summary>
    /// When true and seat2 has no session, try localhost RDP auto-logon (often fails on client Windows).
    /// Default false — use Switch User to log in seat2 once.
    /// </summary>
    public bool AutoLogonSeat2ViaRdp { get; set; }

    /// <summary>
    /// Default GpuDirect (no RDP). Select Rdp to use the kept DisplayHost path.
    /// </summary>
    public SeatDisplayMode DisplayMode { get; set; } = SeatDisplayMode.GpuDirect;

    /// <summary>GpuDirect-only options (ignored in Rdp mode).</summary>
    public GpuDirectConfig GpuDirect { get; set; } = new();
}
