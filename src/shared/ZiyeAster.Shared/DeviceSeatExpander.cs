using System.Text.RegularExpressions;

namespace ZiyeAster.Shared;

/// <summary>
/// Gaming mice/keyboards often expose multiple HID collections.
/// Assigning only one collection leaves sibling pointer/keyboard interfaces on seat 1.
/// </summary>
public static class DeviceSeatExpander
{
    // HID\VID_XXXX&PID_YYYY...
    private static readonly Regex VidPid = new(
        @"^(HID\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string? TryGetVidPidKey(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            return null;
        }

        var m = VidPid.Match(instanceId.Trim());
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
    }

    /// <summary>
    /// If any keyboard/mouse under a VID/PID is seat 2, move all keyboard/mouse
    /// siblings under that VID/PID to seat 2 as well.
    /// </summary>
    public static void ExpandSeat2Siblings(IList<DeviceAssignment> devices)
    {
        var seat2Keys = devices
            .Where(d => d.SeatId == 2 && d.Kind is DeviceKind.Keyboard or DeviceKind.Mouse)
            .Select(d => TryGetVidPidKey(d.InstanceId))
            .Where(k => k is not null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (seat2Keys.Count == 0)
        {
            return;
        }

        foreach (var d in devices)
        {
            if (d.Kind is not (DeviceKind.Keyboard or DeviceKind.Mouse))
            {
                continue;
            }

            var key = TryGetVidPidKey(d.InstanceId);
            if (key is not null && seat2Keys.Contains(key))
            {
                d.SeatId = 2;
            }
        }
    }
}
