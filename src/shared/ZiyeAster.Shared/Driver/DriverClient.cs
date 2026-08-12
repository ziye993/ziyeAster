using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ZiyeAster.Shared.Driver;

public sealed class DriverClient : IDisposable
{
    public const string UserPath = @"\\.\ZiyeAsterControl";

    // Must match ZiyeAsterProtocol.h (#pragma pack(1))
    private const int InstanceIdChars = 190;
    private const int MappingSize = (InstanceIdChars * 2) + 4; // WCHAR[] + SeatId+Kind+Reserved[2]
    private const int MaxMappings = 64;
    private const int PolicySize = 4 + 4 + (MaxMappings * MappingSize);

    private SafeFileHandle? _handle;

    public bool IsOpen => _handle is { IsInvalid: false };

    public bool TryOpen()
    {
        _handle?.Dispose();
        _handle = CreateFile(
            UserPath,
            GenericRead | GenericWrite,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            0,
            IntPtr.Zero);

        return IsOpen;
    }

    public DriverVersion GetVersion()
    {
        EnsureOpen();
        var buffer = new byte[8];
        if (!DeviceIoControl(_handle!, IoctlGetVersion, null, 0, buffer, buffer.Length, out _, IntPtr.Zero))
        {
            throw new InvalidOperationException($"GET_VERSION failed: {Marshal.GetLastWin32Error()}");
        }

        return new DriverVersion(
            BitConverter.ToUInt32(buffer, 0),
            BitConverter.ToUInt32(buffer, 4));
    }

    public void SetPolicy(bool enabled, IReadOnlyList<DeviceMapping> mappings)
    {
        EnsureOpen();
        var policy = new byte[PolicySize];
        policy[0] = (byte)(enabled ? 1 : 0);
        var count = Math.Min(mappings.Count, MaxMappings);
        BitConverter.TryWriteBytes(policy.AsSpan(4, 4), (uint)count);

        for (var i = 0; i < count; i++)
        {
            var offset = 8 + (i * MappingSize);
            var m = mappings[i];
            var id = (m.InstanceId ?? "").Trim().ToUpperInvariant();
            var idBytes = Encoding.Unicode.GetBytes(id);
            var copy = Math.Min(idBytes.Length, (InstanceIdChars - 1) * 2);
            Buffer.BlockCopy(idBytes, 0, policy, offset, copy);
            // remaining WCHAR slots already 0 from array init (NUL padding)
            policy[offset + (InstanceIdChars * 2)] = (byte)m.SeatId;
            policy[offset + (InstanceIdChars * 2) + 1] = (byte)m.Kind;
        }

        if (!DeviceIoControl(_handle!, IoctlSetPolicy, policy, policy.Length, null, 0, out _, IntPtr.Zero))
        {
            throw new InvalidOperationException($"SET_POLICY failed: {Marshal.GetLastWin32Error()}");
        }
    }

    public DriverStats GetStats()
    {
        EnsureOpen();
        var buffer = new byte[4 * 5 + 1 + 3 + 4]; // ZIYEASTER_STATS pack(1)
        if (!DeviceIoControl(_handle!, IoctlGetStats, null, 0, buffer, buffer.Length, out var returned, IntPtr.Zero) ||
            returned < 24)
        {
            throw new InvalidOperationException($"GET_STATS failed: {Marshal.GetLastWin32Error()}");
        }

        return new DriverStats(
            BitConverter.ToUInt32(buffer, 0),
            BitConverter.ToUInt32(buffer, 4),
            BitConverter.ToUInt32(buffer, 8),
            BitConverter.ToUInt32(buffer, 12),
            BitConverter.ToUInt32(buffer, 16),
            buffer[20] != 0,
            BitConverter.ToUInt32(buffer, 24));
    }

    public bool TryDequeueInput(out InputEvent evt)
    {
        EnsureOpen();
        var buffer = new byte[4 + 1 + 1 + 2 + 4 + 32 + 64];
        if (!DeviceIoControl(_handle!, IoctlDequeueInput, null, 0, buffer, buffer.Length, out var returned, IntPtr.Zero))
        {
            evt = default;
            return false;
        }

        if (returned < 44)
        {
            evt = default;
            return false;
        }

        var seat = buffer[4];
        var kind = buffer[5];
        var reportLen = BitConverter.ToUInt32(buffer, 8);
        var hash = new byte[32];
        Buffer.BlockCopy(buffer, 12, hash, 0, 32);
        var report = new byte[Math.Min(reportLen, 64u)];
        Buffer.BlockCopy(buffer, 44, report, 0, report.Length);
        evt = new InputEvent(seat, kind, hash, report);
        return true;
    }

    private void EnsureOpen()
    {
        if (!IsOpen)
        {
            throw new InvalidOperationException("Driver control device is not open.");
        }
    }

    public void Dispose() => _handle?.Dispose();

    public readonly record struct DriverVersion(uint Major, uint Minor);
    public readonly record struct DeviceMapping(string InstanceId, int SeatId, DeviceKind Kind);
    public readonly record struct InputEvent(byte SeatId, byte DeviceKind, byte[] InstanceHash, byte[] Report);
    public readonly record struct DriverStats(
        uint FilterDeviceCount,
        uint ConnectHookedCount,
        uint DivertEnqueueCount,
        uint PassthroughCount,
        uint LookupMissCount,
        bool PolicyEnabled,
        uint MappingCount);

    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x1;
    private const uint FileShareWrite = 0x2;
    private const uint OpenExisting = 3;
    private const uint FileDevice = 0x8371;

    private static uint CtlCode(uint deviceType, uint function, uint method, uint access) =>
        (deviceType << 16) | (access << 14) | (function << 2) | method;

    private static readonly uint IoctlGetVersion = CtlCode(FileDevice, 0x800, 0, 0);
    private static readonly uint IoctlSetPolicy = CtlCode(FileDevice, 0x801, 0, 0);
    private static readonly uint IoctlDequeueInput = CtlCode(FileDevice, 0x803, 0, 0);
    private static readonly uint IoctlGetStats = CtlCode(FileDevice, 0x804, 0, 0);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        byte[]? lpInBuffer,
        int nInBufferSize,
        byte[]? lpOutBuffer,
        int nOutBufferSize,
        out int lpBytesReturned,
        IntPtr lpOverlapped);
}
