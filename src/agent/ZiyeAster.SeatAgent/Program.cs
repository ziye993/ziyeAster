using System.Runtime.InteropServices;
using System.Text.Json;
using ZiyeAster.Shared.Ipc;

namespace ZiyeAster.SeatAgent;

internal static class Program
{
    // Matches ntddkbd.h / ntddmou.h packet layouts from the filter CONNECT path.
    private const int KeyboardInputDataSize = 12; // USHORT*4 + ULONG
    private const int MouseInputDataSize = 24;    // 2*USHORT + 5*ULONG/LONG

    private const ushort KeyMake = 0;
    private const ushort KeyBreak = 1;
    private const ushort KeyE0 = 2;

    private const ushort MouseMoveRelative = 0x00;
    private const ushort MouseMoveAbsolute = 0x01;
    private const ushort MouseLeftButtonDown = 0x0001;
    private const ushort MouseLeftButtonUp = 0x0002;
    private const ushort MouseRightButtonDown = 0x0004;
    private const ushort MouseRightButtonUp = 0x0008;
    private const ushort MouseMiddleButtonDown = 0x0010;
    private const ushort MouseMiddleButtonUp = 0x0020;
    private const ushort MouseWheel = 0x0400;

    private static async Task Main()
    {
        Console.WriteLine("ZiyeAster SeatAgent starting...");

        while (true)
        {
            try
            {
                await using var pipe = new System.IO.Pipes.NamedPipeClientStream(
                    ".", AgentPipeConstants.PipeName, System.IO.Pipes.PipeDirection.In);
                await pipe.ConnectAsync(5000);
                Console.WriteLine("Connected to service.");

                var lenBuf = new byte[4];
                while (pipe.IsConnected)
                {
                    if (!await ReadExactAsync(pipe, lenBuf))
                    {
                        break;
                    }

                    var len = BitConverter.ToInt32(lenBuf, 0);
                    if (len is < 0 or > 1_000_000)
                    {
                        break;
                    }

                    var payload = new byte[len];
                    if (!await ReadExactAsync(pipe, payload))
                    {
                        break;
                    }

                    var dto = JsonSerializer.Deserialize<AgentInputDto>(payload);
                    if (dto?.Report is null || dto.Report.Length == 0)
                    {
                        continue;
                    }

                    Inject(dto);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Agent reconnecting: {ex.Message}");
                await Task.Delay(1000);
            }
        }
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset));
            if (read == 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }

    private static void Inject(AgentInputDto dto)
    {
        if (dto.DeviceKind == 1)
        {
            InjectKeyboardClass(dto.Report);
            return;
        }

        if (dto.DeviceKind == 2)
        {
            InjectMouseClass(dto.Report);
            return;
        }

        // Fallback by packet size if kind missing.
        if (dto.Report.Length >= MouseInputDataSize && dto.Report.Length % MouseInputDataSize == 0)
        {
            InjectMouseClass(dto.Report);
        }
        else if (dto.Report.Length >= KeyboardInputDataSize)
        {
            InjectKeyboardClass(dto.Report);
        }
    }

    private static void InjectKeyboardClass(byte[] report)
    {
        var inputs = new List<INPUT>();
        for (var offset = 0; offset + KeyboardInputDataSize <= report.Length; offset += KeyboardInputDataSize)
        {
            var makeCode = BitConverter.ToUInt16(report, offset + 2);
            var flags = BitConverter.ToUInt16(report, offset + 4);
            if (makeCode == 0)
            {
                continue;
            }

            uint kiFlags = KEYEVENTF_SCANCODE;
            if ((flags & KeyBreak) != 0)
            {
                kiFlags |= KEYEVENTF_KEYUP;
            }

            if ((flags & KeyE0) != 0)
            {
                kiFlags |= KEYEVENTF_EXTENDEDKEY;
            }

            inputs.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = 0,
                        wScan = makeCode,
                        dwFlags = kiFlags
                    }
                }
            });
        }

        if (inputs.Count > 0)
        {
            SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
        }
    }

    private static void InjectMouseClass(byte[] report)
    {
        var inputs = new List<INPUT>();
        for (var offset = 0; offset + MouseInputDataSize <= report.Length; offset += MouseInputDataSize)
        {
            var flags = BitConverter.ToUInt16(report, offset + 2);
            var buttonFlags = BitConverter.ToUInt16(report, offset + 4);
            var buttonData = BitConverter.ToUInt16(report, offset + 6);
            var lastX = BitConverter.ToInt32(report, offset + 12);
            var lastY = BitConverter.ToInt32(report, offset + 16);

            if (lastX != 0 || lastY != 0)
            {
                uint moveFlags = MOUSEEVENTF_MOVE;
                if ((flags & MouseMoveAbsolute) != 0)
                {
                    moveFlags |= MOUSEEVENTF_ABSOLUTE;
                }

                inputs.Add(new INPUT
                {
                    type = INPUT_MOUSE,
                    U = new InputUnion
                    {
                        mi = new MOUSEINPUT
                        {
                            dx = lastX,
                            dy = lastY,
                            dwFlags = moveFlags
                        }
                    }
                });
            }

            void AddButton(ushort maskDown, ushort maskUp, uint downFlag, uint upFlag)
            {
                if ((buttonFlags & maskDown) != 0)
                {
                    inputs.Add(MouseButton(downFlag));
                }

                if ((buttonFlags & maskUp) != 0)
                {
                    inputs.Add(MouseButton(upFlag));
                }
            }

            AddButton(MouseLeftButtonDown, MouseLeftButtonUp, MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP);
            AddButton(MouseRightButtonDown, MouseRightButtonUp, MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP);
            AddButton(MouseMiddleButtonDown, MouseMiddleButtonUp, MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP);

            if ((buttonFlags & MouseWheel) != 0)
            {
                inputs.Add(new INPUT
                {
                    type = INPUT_MOUSE,
                    U = new InputUnion
                    {
                        mi = new MOUSEINPUT
                        {
                            mouseData = (uint)(short)buttonData,
                            dwFlags = MOUSEEVENTF_WHEEL
                        }
                    }
                });
            }
        }

        if (inputs.Count > 0)
        {
            SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
        }
    }

    private static INPUT MouseButton(uint flags) => new()
    {
        type = INPUT_MOUSE,
        U = new InputUnion { mi = new MOUSEINPUT { dwFlags = flags } }
    };

    private const int INPUT_MOUSE = 0;
    private const int INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_SCANCODE = 0x0008;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public int type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
}
