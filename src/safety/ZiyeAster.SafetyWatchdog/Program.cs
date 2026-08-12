using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace ZiyeAster.SafetyWatchdog;

internal static class Program
{
    public const string KeepEventName = @"Global\ZiyeAsterSafetyKeep";
    public const string MutexName = @"Global\ZiyeAsterSafetyWatchdog";
    public const string TaskName = @"ZiyeAster\SafetyWatchdog";
    public const int DefaultSeconds = 20;
    public static readonly string RescueDir = @"C:\ZiyeAsterRescue";
    public static readonly string LogPath = Path.Combine(RescueDir, "safety-watchdog.log");

    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Directory.CreateDirectory(RescueDir);

        var seconds = DefaultSeconds;
        var mode = "auto"; // auto | headless | ui
        foreach (var a in args)
        {
            if (string.Equals(a, "--headless", StringComparison.OrdinalIgnoreCase)) mode = "headless";
            if (string.Equals(a, "--ui", StringComparison.OrdinalIgnoreCase)) mode = "ui";
            if (a.StartsWith("--seconds=", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(a["--seconds=".Length..], out var s) && s > 0)
            {
                seconds = s;
            }
        }

        using var keepEvent = CreateOrOpenKeepEvent();

        if (mode == "ui")
        {
            Application.Run(new CountdownForm(seconds, keepEvent, isUiOnly: true));
            return;
        }

        if (!TryAcquireControllerMutex(out var mutex))
        {
            Log("Secondary instance: signaling KEEP.");
            keepEvent.Set();
            return;
        }

        using (mutex)
        {
            Log($"Controller started. seconds={seconds} mode={mode}");
            // From SYSTEM boot task: run timer here, and try spawn visible UI into console session.
            if (mode is "headless" or "auto")
            {
                TrySpawnUiInConsoleSession(seconds);
                RunHeadlessCountdown(seconds, keepEvent);
            }
            else
            {
                Application.Run(new CountdownForm(seconds, keepEvent, isUiOnly: false));
            }
        }
    }

    private static void TrySpawnUiInConsoleSession(int seconds)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                return;

            var args = $"--ui --seconds={seconds}";
            if (SessionLauncher.TryLaunchInActiveConsole(exe, args, out var detail))
                Log("Spawned UI in console session: " + detail);
            else
                Log("UI spawn skipped/failed: " + detail);
        }
        catch (Exception ex)
        {
            Log("UI spawn exception: " + ex.Message);
        }
    }

    private static bool TryAcquireControllerMutex(out Mutex mutex)
    {
        mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (createdNew)
            return true;
        try { mutex.Dispose(); } catch { /* ignore */ }
        mutex = null!;
        return false;
    }

    private static EventWaitHandle CreateOrOpenKeepEvent()
    {
        var security = new EventWaitHandleSecurity();
        security.AddAccessRule(new EventWaitHandleAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            EventWaitHandleRights.FullControl,
            AccessControlType.Allow));

        try
        {
            // Positional args: avoid named-arg mismatch across .NET preview builds.
            return EventWaitHandleAcl.Create(
                false,
                EventResetMode.ManualReset,
                KeepEventName,
                out _,
                security);
        }
        catch
        {
            try { return EventWaitHandle.OpenExisting(KeepEventName); }
            catch
            {
                return new EventWaitHandle(false, EventResetMode.ManualReset, KeepEventName);
            }
        }
    }

    private static void RunHeadlessCountdown(int seconds, EventWaitHandle keepEvent)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            if (keepEvent.WaitOne(0))
            {
                Log("KEEP signaled. Skipping uninstall.");
                return;
            }
            Thread.Sleep(200);
        }

        if (keepEvent.WaitOne(0))
        {
            Log("KEEP signaled at deadline. Skipping uninstall.");
            return;
        }

        Log("Timeout without KEEP. Uninstalling filter.");
        DriverUninstaller.UninstallAll();
        DriverUninstaller.Reboot();
    }

    public static void Log(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}";
        try { File.AppendAllText(LogPath, line + Environment.NewLine); } catch { /* ignore */ }
        Debug.WriteLine(line);
    }
}

internal sealed class CountdownForm : Form
{
    private readonly EventWaitHandle _keepEvent;
    private readonly System.Windows.Forms.Timer _uiTimer;
    private readonly Label _label;
    private readonly Button _keepButton;
    private readonly Button _uninstallButton;
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private readonly int _seconds;
    private readonly bool _isUiOnly;
    private bool _finished;
    private int _lastShown = -1;

    public CountdownForm(int seconds, EventWaitHandle keepEvent, bool isUiOnly)
    {
        _seconds = seconds;
        _keepEvent = keepEvent;
        _isUiOnly = isUiOnly;

        Text = "ZiyeAster 驱动安全看门狗";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ClientSize = new Size(500, 200);
        ShowInTaskbar = true;

        _label = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Top,
            Height = 110,
            Padding = new Padding(16),
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Microsoft YaHei UI", 11F),
        };

        _keepButton = new Button
        {
            Text = "暂时不卸载（键鼠正常）",
            Width = 220,
            Height = 36,
        };
        _keepButton.Click += (_, _) => KeepDriver();

        _uninstallButton = new Button
        {
            Text = "立即卸载并重启",
            Width = 150,
            Height = 36,
        };
        _uninstallButton.Click += (_, _) =>
        {
            _keepEvent.Reset();
            // UI-only should ask controller via absence of KEEP; for safety also uninstall locally.
            UninstallLocally();
        };

        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 56,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(12),
            WrapContents = false,
        };
        panel.Controls.Add(_keepButton);
        panel.Controls.Add(_uninstallButton);

        Controls.Add(panel);
        Controls.Add(_label);
        UpdateLabel(_seconds);

        _uiTimer = new System.Windows.Forms.Timer { Interval = 200 };
        _uiTimer.Tick += (_, _) => OnTick();
        Load += (_, _) => _uiTimer.Start();
        FormClosing += OnFormClosing;
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_finished)
            return;
        KeepDriver();
    }

    private void OnTick()
    {
        if (_finished)
            return;

        if (_keepEvent.WaitOne(0))
        {
            Finish("已保留驱动（本轮不卸载）。");
            return;
        }

        var left = Math.Max(0, (int)Math.Ceiling(_seconds - _sw.Elapsed.TotalSeconds));
        if (left != _lastShown)
            UpdateLabel(left);

        if (left <= 0)
        {
            if (_isUiOnly)
            {
                // Controller headless does uninstall; UI just closes.
                Finish("倒计时结束。若未点保留，系统将自动卸载并重启。");
            }
            else
            {
                UninstallLocally();
            }
        }
    }

    private void UpdateLabel(int left)
    {
        _lastShown = left;
        _label.Text =
            $"开机安全倒计时：{left} 秒\r\n\r\n" +
            "键鼠可用 → 点「暂时不卸载」。\r\n" +
            "键鼠不可用 / 未操作 → 到期自动卸载驱动并重启。";
    }

    private void KeepDriver()
    {
        if (_finished)
            return;
        _keepEvent.Set();
        Finish("已选择暂时保留驱动。下次开机仍会倒计时保护。");
    }

    private void UninstallLocally()
    {
        if (_finished)
            return;
        _finished = true;
        _uiTimer.Stop();
        _keepButton.Enabled = false;
        _uninstallButton.Enabled = false;
        _label.Text = "正在卸载驱动并准备重启…";
        Program.Log("UI requested uninstall.");
        try { DriverUninstaller.UninstallAll(); }
        catch (Exception ex) { Program.Log("Uninstall exception: " + ex.Message); }
        DriverUninstaller.Reboot();
        Close();
    }

    private void Finish(string message)
    {
        if (_finished)
            return;
        _finished = true;
        _uiTimer.Stop();
        Program.Log(message);
        _label.Text = message;
        _keepButton.Enabled = false;
        _uninstallButton.Enabled = false;
        var closeTimer = new System.Windows.Forms.Timer { Interval = 1500 };
        closeTimer.Tick += (_, _) =>
        {
            closeTimer.Stop();
            Close();
        };
        closeTimer.Start();
    }
}

internal static class SessionLauncher
{
    public static bool TryLaunchInActiveConsole(string exePath, string arguments, out string detail)
    {
        detail = "";
        var sessionId = WTSGetActiveConsoleSessionId();
        if (sessionId == 0xFFFFFFFF)
        {
            detail = "no active console session";
            return false;
        }

        if (!WTSQueryUserToken(sessionId, out var userToken))
        {
            // At logon screen token query can fail; still try SYSTEM create on Winlogon desktop via task.
            detail = "WTSQueryUserToken failed err=" + Marshal.GetLastWin32Error();
            return TrySchtasksOnce(exePath, arguments, out detail);
        }

        try
        {
            if (!DuplicateTokenEx(
                    userToken,
                    0x10000000, // MAXIMUM_ALLOWED
                    IntPtr.Zero,
                    SecurityImpersonationLevel.SecurityImpersonation,
                    TokenType.TokenPrimary,
                    out var primaryToken))
            {
                detail = "DuplicateTokenEx failed err=" + Marshal.GetLastWin32Error();
                return false;
            }

            try
            {
                var si = new STARTUPINFO();
                si.cb = Marshal.SizeOf<STARTUPINFO>();
                // Winlogon desktop: visible on login UI when possible.
                si.lpDesktop = @"winsta0\Default";

                var cmd = $"\"{exePath}\" {arguments}";
                var created = CreateProcessAsUser(
                    primaryToken,
                    null,
                    cmd,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    0,
                    IntPtr.Zero,
                    Path.GetDirectoryName(exePath),
                    ref si,
                    out var pi);

                if (!created)
                {
                    // Retry on Winlogon desktop (login screen).
                    si.lpDesktop = @"winsta0\Winlogon";
                    created = CreateProcessAsUser(
                        primaryToken,
                        null,
                        cmd,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        false,
                        0,
                        IntPtr.Zero,
                        Path.GetDirectoryName(exePath),
                        ref si,
                        out pi);
                }

                if (!created)
                {
                    detail = "CreateProcessAsUser failed err=" + Marshal.GetLastWin32Error();
                    return false;
                }

                CloseHandle(pi.hThread);
                CloseHandle(pi.hProcess);
                detail = $"session={sessionId}";
                return true;
            }
            finally
            {
                CloseHandle(primaryToken);
            }
        }
        finally
        {
            CloseHandle(userToken);
        }
    }

    private static bool TrySchtasksOnce(string exePath, string arguments, out string detail)
    {
        detail = "fallback schtasks";
        try
        {
            var tr = $"\"{exePath}\" {arguments}";
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Create /TN \"ZiyeAster\\SafetyWatchdogUiOnce\" /TR {Quote(tr)} /SC ONCE /ST 00:00 /RL HIGHEST /F",
                CreateNoWindow = true,
                UseShellExecute = false,
            });
            p?.WaitForExit(5000);
            detail = "scheduled UI once (best effort)";
            return false;
        }
        catch (Exception ex)
        {
            detail = ex.Message;
            return false;
        }
    }

    private static string Quote(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";

    private enum SecurityImpersonationLevel
    {
        SecurityImpersonation = 2
    }

    private enum TokenType
    {
        TokenPrimary = 1
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(
        IntPtr hExistingToken,
        uint dwDesiredAccess,
        IntPtr lpTokenAttributes,
        SecurityImpersonationLevel impersonationLevel,
        TokenType tokenType,
        out IntPtr phNewToken);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUser(
        IntPtr hToken,
        string? lpApplicationName,
        string lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        bool bInheritHandles,
        int dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}

internal static class DriverUninstaller
{
    private const string KbdGuid = "{4D36E96B-E325-11CE-BFC1-08002BE10318}";
    private const string MouGuid = "{4D36E96F-E325-11CE-BFC1-08002BE10318}";
    private const string FilterName = "ZiyeAsterHidFilter";

    public static void UninstallAll()
    {
        Program.Log("UninstallAll begin");
        RemoveUpperFilter(KbdGuid);
        RemoveUpperFilter(MouGuid);
        RunHidden("sc.exe", "stop ZiyeAsterHidFilter");
        RunHidden("sc.exe", "delete ZiyeAsterHidFilter");

        var sys = Path.Combine(Environment.SystemDirectory, "drivers", "ZiyeAsterHidFilter.sys");
        try
        {
            if (File.Exists(sys))
                File.Delete(sys);
        }
        catch (Exception ex)
        {
            Program.Log("Delete sys failed: " + ex.Message);
        }

        RunHidden("schtasks.exe", $"/Delete /TN \"{Program.TaskName}\" /F");
        Program.Log("UninstallAll done");
    }

    private static void RemoveUpperFilter(string classGuid)
    {
        var keyPath = $@"SYSTEM\CurrentControlSet\Control\Class\{classGuid}";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(keyPath, writable: true);
            if (key is null)
                return;

            var raw = key.GetValue("UpperFilters");
            if (raw is null)
                return;

            var list = raw switch
            {
                string s => new[] { s },
                string[] arr => arr,
                _ => Array.Empty<string>()
            };

            var next = list
                .Where(x => !string.IsNullOrWhiteSpace(x) &&
                            !string.Equals(x, FilterName, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (next.Length == list.Length)
                return;

            if (next.Length == 0)
                key.DeleteValue("UpperFilters", throwOnMissingValue: false);
            else
                key.SetValue("UpperFilters", next, RegistryValueKind.MultiString);

            Program.Log($"UpperFilters cleaned on {classGuid}");
        }
        catch (Exception ex)
        {
            Program.Log($"UpperFilters cleanup failed on {classGuid}: {ex.Message}");
        }
    }

    public static void Reboot()
    {
        Program.Log("Rebooting...");
        RunHidden("shutdown.exe", "/r /t 3 /c \"ZiyeAster safety: driver uninstalled\"");
    }

    private static void RunHidden(string fileName, string arguments)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                CreateNoWindow = true,
                UseShellExecute = false,
            });
            p?.WaitForExit(8000);
        }
        catch (Exception ex)
        {
            Program.Log($"{fileName} failed: {ex.Message}");
        }
    }
}
