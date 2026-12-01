using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ZiyeAster.Shared.Driver;

/// <summary>
/// User-mode client for \\.\ZiyeAsterDisplayBind (must match ZiyeAsterDisplayBindProtocol.h).
/// </summary>
public sealed class DisplayBindClient : IDisposable
{
    public const string UserPath = @"\\.\ZiyeAsterDisplayBind";
    public const uint CapControlPlane = 0x00000001;
    public const uint CapPresentPath = 0x00000002;

    private const int GdiNameChars = 64;
    private const int MaxTargets = 16;
    private const int TargetSize = 4 + 1 + 1 + 2 + 4 + (GdiNameChars * 2);
    private const int TargetsSize = 4 + (MaxTargets * TargetSize);
    private const int SetBindingSize = 4 + 4 + 4 + 4 + 4 + (GdiNameChars * 2) + (GdiNameChars * 2);
    private const int SetBindingResultSize = 1 + 3 + 4;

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

    public DisplayBindVersion GetVersion()
    {
        EnsureOpen();
        var buffer = new byte[12];
        if (!DeviceIoControl(_handle!, IoctlGetVersion, null, 0, buffer, buffer.Length, out _, IntPtr.Zero))
        {
            throw new InvalidOperationException($"DISPLAYBIND GET_VERSION failed: {Marshal.GetLastWin32Error()}");
        }

        return new DisplayBindVersion(
            BitConverter.ToUInt32(buffer, 0),
            BitConverter.ToUInt32(buffer, 4),
            BitConverter.ToUInt32(buffer, 8));
    }

    public DisplayBindTargets GetTargets()
    {
        EnsureOpen();
        var buffer = new byte[TargetsSize];
        if (!DeviceIoControl(_handle!, IoctlGetTargets, null, 0, buffer, buffer.Length, out var returned, IntPtr.Zero) ||
            returned < 4)
        {
            throw new InvalidOperationException($"DISPLAYBIND GET_TARGETS failed: {Marshal.GetLastWin32Error()}");
        }

        var count = Math.Min((int)BitConverter.ToUInt32(buffer, 0), MaxTargets);
        var list = new List<DisplayBindTarget>(count);
        for (var i = 0; i < count; i++)
        {
            var offset = 4 + (i * TargetSize);
            var targetId = BitConverter.ToUInt32(buffer, offset);
            var connected = buffer[offset + 4] != 0;
            var seatId = buffer[offset + 5];
            var sessionId = BitConverter.ToUInt32(buffer, offset + 8);
            var gdi = ReadFixedUnicode(buffer, offset + 12, GdiNameChars);
            list.Add(new DisplayBindTarget(targetId, connected, seatId, sessionId, gdi));
        }

        return new DisplayBindTargets(list);
    }

    public DisplayBindSetResult SetBinding(DisplayBindSetRequest request)
    {
        EnsureOpen();
        var input = new byte[SetBindingSize];
        input[0] = (byte)(request.Enabled ? 1 : 0);
        BitConverter.TryWriteBytes(input.AsSpan(4, 4), request.Seat1TargetId);
        BitConverter.TryWriteBytes(input.AsSpan(8, 4), request.Seat2TargetId);
        BitConverter.TryWriteBytes(input.AsSpan(12, 4), request.Seat1SessionId);
        BitConverter.TryWriteBytes(input.AsSpan(16, 4), request.Seat2SessionId);
        WriteFixedUnicode(input, 20, GdiNameChars, request.Seat1GdiName);
        WriteFixedUnicode(input, 20 + (GdiNameChars * 2), GdiNameChars, request.Seat2GdiName);

        var output = new byte[SetBindingResultSize];
        if (!DeviceIoControl(
                _handle!,
                IoctlSetBinding,
                input,
                input.Length,
                output,
                output.Length,
                out var returned,
                IntPtr.Zero) ||
            returned < SetBindingResultSize)
        {
            throw new InvalidOperationException($"DISPLAYBIND SET_BINDING failed: {Marshal.GetLastWin32Error()}");
        }

        return new DisplayBindSetResult(output[0] != 0, BitConverter.ToUInt32(output, 4));
    }

    public void ClearBinding()
    {
        EnsureOpen();
        if (!DeviceIoControl(_handle!, IoctlClearBinding, null, 0, null, 0, out _, IntPtr.Zero))
        {
            throw new InvalidOperationException($"DISPLAYBIND CLEAR_BINDING failed: {Marshal.GetLastWin32Error()}");
        }
    }

    private void EnsureOpen()
    {
        if (!IsOpen)
        {
            throw new InvalidOperationException("DisplayBind control device is not open.");
        }
    }

    public void Dispose() => _handle?.Dispose();

    public readonly record struct DisplayBindVersion(uint Major, uint Minor, uint Capabilities)
    {
        public bool HasControlPlane => (Capabilities & CapControlPlane) != 0;
        public bool HasPresentPath => (Capabilities & CapPresentPath) != 0;
    }

    public readonly record struct DisplayBindTarget(
        uint TargetId,
        bool Connected,
        byte SeatId,
        uint SessionId,
        string GdiDeviceName);

    public sealed record DisplayBindTargets(IReadOnlyList<DisplayBindTarget> Targets);

    public sealed record DisplayBindSetRequest(
        bool Enabled,
        uint Seat1TargetId,
        uint Seat2TargetId,
        uint Seat1SessionId,
        uint Seat2SessionId,
        string Seat1GdiName,
        string Seat2GdiName);

    public readonly record struct DisplayBindSetResult(bool PresentActive, uint DetailNtStatus);

    private static string ReadFixedUnicode(byte[] buffer, int offset, int charCount)
    {
        var maxBytes = charCount * 2;
        var end = offset;
        var limit = offset + maxBytes;
        while (end + 1 < limit && (buffer[end] != 0 || buffer[end + 1] != 0))
        {
            end += 2;
        }

        return Encoding.Unicode.GetString(buffer, offset, end - offset);
    }

    private static void WriteFixedUnicode(byte[] buffer, int offset, int charCount, string value)
    {
        var text = (value ?? "").Trim();
        var bytes = Encoding.Unicode.GetBytes(text);
        var copy = Math.Min(bytes.Length, (charCount - 1) * 2);
        Buffer.BlockCopy(bytes, 0, buffer, offset, copy);
    }

    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x1;
    private const uint FileShareWrite = 0x2;
    private const uint OpenExisting = 3;
    private const uint FileDevice = 0x8372;

    private static uint CtlCode(uint deviceType, uint function, uint method, uint access) =>
        (deviceType << 16) | (access << 14) | (function << 2) | method;

    private static readonly uint IoctlGetVersion = CtlCode(FileDevice, 0x800, 0, 0);
    private static readonly uint IoctlGetTargets = CtlCode(FileDevice, 0x801, 0, 0);
    private static readonly uint IoctlSetBinding = CtlCode(FileDevice, 0x802, 0, 0);
    private static readonly uint IoctlClearBinding = CtlCode(FileDevice, 0x803, 0, 0);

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
