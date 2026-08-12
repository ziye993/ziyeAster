using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using ZiyeAster.Shared;
using ZiyeAster.Shared.Driver;

namespace ZiyeAster.Service;

public sealed class SeatSessionManager
{
    private readonly ILogger<SeatSessionManager> _logger;
    private readonly AgentIpcServer _agentIpc;

    public SeatSessionManager(ILogger<SeatSessionManager> logger, AgentIpcServer agentIpc)
    {
        _logger = logger;
        _agentIpc = agentIpc;
    }

    public int? Seat2SessionId { get; private set; }

    public (bool Ok, string Message) EnsureSeat2Ready(
        string userName,
        string? password = null,
        bool allowRdpAutoLogon = false)
    {
        CredentialStore.ImportPlaintextSeedIfPresent();

        var wanted = NormalizeUserName(userName);
        if (string.IsNullOrWhiteSpace(wanted))
        {
            return (false, "座位 2 用户名为空。");
        }

        password ??= CredentialStore.TryGetPassword(wanted);

        var match = FindUserSession(wanted);
        if (match is null && allowRdpAutoLogon && !string.IsNullOrEmpty(password))
        {
            _logger.LogInformation("No session for {User}; attempting auto-logon via RDP", wanted);
            var logon = TryAutoLogonSeat2(wanted, password);
            if (!logon.Ok)
            {
                return logon;
            }

            match = FindUserSession(wanted);
        }

        if (match is null)
        {
            var sessions = QuerySessions();
            var summary = string.Join("；",
                sessions
                    .Where(s => !string.IsNullOrWhiteSpace(s.UserName))
                    .Select(s => $"{s.UserName}(会话{s.SessionId},{DescribeState(s.State)})"));
            if (string.IsNullOrWhiteSpace(summary))
            {
                summary = "（无已登录用户会话）";
            }

            return (false,
                $"未找到账户 {wanted} 的可用会话。当前：{summary}。" +
                "请先「切换用户」登录座位 2，再切回座位 1（不要注销），然后重新启用。");
        }

        Seat2SessionId = match.SessionId;
        if (_agentIpc.HasConnectedAgent)
        {
            return (true, $"已附着会话 {match.SessionId}（Agent 已连接）");
        }

        var agentPath = EnsureAgentInstalled();
        if (!File.Exists(agentPath))
        {
            return (false, $"找不到 SeatAgent：{agentPath}");
        }

        if (!LaunchInSession(match.SessionId, agentPath, $"\"{agentPath}\"", out var error))
        {
            return (false, $"无法在座位 2 会话启动 Agent：{error}");
        }

        for (var i = 0; i < 40 && !_agentIpc.HasConnectedAgent; i++)
        {
            Thread.Sleep(100);
        }

        if (!_agentIpc.HasConnectedAgent)
        {
            return (false, $"已在会话 {match.SessionId} 启动 Agent，但尚未连上管道。请再点一次启用。");
        }

        return (true, $"已附着会话 {match.SessionId}（{match.UserName}，{DescribeState(match.State)}）");
    }

    public void DetachSeat2()
    {
        StopSeat2Display();
        Seat2SessionId = null;
    }

    /// <summary>
    /// Show seat-2 desktop on the configured physical monitor via local RDP viewer (in seat-1 session).
    /// Display enumeration must NOT run in Session 0 (LocalSystem sees zero monitors).
    /// Geometry is resolved by DisplayHost inside the interactive console session.
    /// </summary>
    public (bool Ok, string Message) StartSeat2Display(AppConfig config, string? password)
    {
        StopSeat2Display();

        password ??= CredentialStore.TryGetPassword(config.Seat2.UserName);
        if (string.IsNullOrEmpty(password))
        {
            return (false,
                "座位 2 画面需要密码才能建立本机 RDP 显示。请在面板填写座位 2 密码并保存后重试。");
        }

        if (!EnsureRemoteDesktopEnabled(out var rdpErr))
        {
            return (false, rdpErr);
        }

        var host = CredentialStore.TryGetLocalIPv4();
        if (string.IsNullOrWhiteSpace(host))
        {
            return (false, "找不到本机 IPv4，无法把座位 2 投到副屏。");
        }

        var displayName = string.IsNullOrWhiteSpace(config.Seat2.DisplayDeviceName)
            ? ""
            : config.Seat2.DisplayDeviceName.Trim();

        var launchSession = (int)WTSGetActiveConsoleSessionId();
        if (launchSession <= 0 || launchSession == unchecked((int)0xFFFFFFFF))
        {
            return (false, "没有控制台会话，无法在副屏启动显示宿主。");
        }

        var consoleBefore = launchSession;
        var seat1Session = FindActiveConsoleSession();

        var cmdkey = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmdkey.exe");
        if (File.Exists(cmdkey))
        {
            var cmd =
                $"\"{cmdkey}\" /generic:TERMSRV/{host} /user:.\\{config.Seat2.UserName} /pass:{EscapeCmdArg(password)}";
            if (!LaunchInSession(launchSession, cmdkey, cmd, out var credErr))
            {
                return (false, $"写入 RDP 凭据失败：{credErr}");
            }

            Thread.Sleep(300);
        }

        // Placeholder geometry — DisplayHost rewrites winposstr after enumerating in the user session.
        var rdpPath = WriteSeat2DisplayRdpFile(host, config.Seat2.UserName, width: 1920, height: 1080, x: 0, y: 0);
        var hostExe = EnsureDisplayHostInstalled();
        if (!File.Exists(hostExe))
        {
            return (false, $"找不到 DisplayHost：{hostExe}");
        }

        var displayArg = string.IsNullOrWhiteSpace(displayName) ? "" : $" --display \"{displayName}\"";
        var hostCmd = $"\"{hostExe}\" --rdp \"{rdpPath}\"{displayArg}";
        if (!LaunchInSession(launchSession, hostExe, hostCmd, out var launchErr))
        {
            return (false, $"启动 DisplayHost 失败：{launchErr}");
        }

        Thread.Sleep(1200);
        try
        {
            var consoleNow = (int)WTSGetActiveConsoleSessionId();
            var seat1Id = seat1Session?.SessionId ?? consoleBefore;
            if (seat1Id > 0 && consoleNow != seat1Id)
            {
                if (WTSConnectSession((uint)seat1Id, (uint)consoleNow, "", true))
                {
                    _logger.LogInformation("Restored console to seat1 after display host start");
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Console restore after display host failed");
        }

        var label = string.IsNullOrWhiteSpace(displayName) ? "副屏(自动)" : displayName;
        _logger.LogInformation("Seat2 display host started target={Display} via {Host}", label, host);
        return (true, $"座位 2 画面已投到 {label}");
    }

    public void StopSeat2Display()
    {
        try
        {
            foreach (var name in new[] { "ZiyeAster.DisplayHost", "mstsc" })
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try
                    {
                        // Only kill mstsc that we likely started — title check is best-effort in service session.
                        if (name.Equals("mstsc", StringComparison.OrdinalIgnoreCase))
                        {
                            // Avoid killing unrelated admin RDP if any; DisplayHost exit usually closes its child.
                            continue;
                        }

                        p.Kill(entireProcessTree: true);
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "StopSeat2Display failed");
        }
    }

    public Task ForwardInputToSeat2Async(DriverClient.InputEvent evt, CancellationToken ct) =>
        _agentIpc.BroadcastInputAsync(evt, ct);

    private string EnsureDisplayHostInstalled()
    {
        var sourceDir = AppContext.BaseDirectory;
        var sourceExe = Path.Combine(sourceDir, "ZiyeAster.DisplayHost.exe");
        var destDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ZiyeAster",
            "display");
        Directory.CreateDirectory(destDir);

        if (File.Exists(sourceExe))
        {
            foreach (var file in Directory.EnumerateFiles(sourceDir))
            {
                var name = Path.GetFileName(file);
                if (name.StartsWith("ZiyeAster.DisplayHost", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("ZiyeAster.Shared", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        File.Copy(file, Path.Combine(destDir, name), overwrite: true);
                    }
                    catch (IOException)
                    {
                        // locked — use existing
                    }
                }
            }
        }

        var destExe = Path.Combine(destDir, "ZiyeAster.DisplayHost.exe");
        return File.Exists(destExe) ? destExe : sourceExe;
    }

    private static string WriteSeat2DisplayRdpFile(
        string host,
        string userName,
        int width,
        int height,
        int x,
        int y)
    {
        var dir = Path.Combine(ConfigStore.ConfigDirectory, "rdp");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "seat2-display.rdp");
        var content =
            $"""
             screen mode id:i:1
             use multimon:i:0
             desktopwidth:i:{width}
             desktopheight:i:{height}
             session bpp:i:32
             winposstr:s:0,1,{x},{y},{x + width},{y + height}
             compression:i:1
             keyboardhook:i:1
             displayconnectionbar:i:0
             disable wallpaper:i:1
             disable full window drag:i:1
             allow font smoothing:i:0
             redirectclipboard:i:0
             redirectprinters:i:0
             redirectcomports:i:0
             redirectsmartcards:i:0
             prompt for credentials:i:0
             prompt for credentials on client:i:0
             authentication level:i:0
             enablecredsspsupport:i:1
             negotiate security layer:i:1
             full address:s:{host}
             username:s:{userName}
             domain:s:.
             """;
        File.WriteAllText(path, content.Replace("\r\n", "\n").Replace("\n", "\r\n"), Encoding.Unicode);
        return path;
    }

    private SessionInfo? FindUserSession(string wanted)
    {
        var sessions = QuerySessions();
        _logger.LogInformation(
            "Looking for seat2 user '{User}'. Sessions: {Sessions}",
            wanted,
            string.Join(" | ", sessions.Select(s => $"#{s.SessionId} '{s.UserName}' {s.State}")));

        return sessions.FirstOrDefault(s =>
            UserMatches(s.UserName, wanted) &&
            s.State is WtsConnectState.Active
                or WtsConnectState.Connected
                or WtsConnectState.Disconnected);
    }

    private (bool Ok, string Message) TryAutoLogonSeat2(string userName, string password)
    {
        var consoleBefore = (int)WTSGetActiveConsoleSessionId();
        var seat1Session = FindActiveConsoleSession();

        if (!EnsureRemoteDesktopEnabled(out var rdpErr))
        {
            return (false, rdpErr);
        }

        var host = CredentialStore.TryGetLocalIPv4();
        if (string.IsNullOrWhiteSpace(host))
        {
            return (false, "找不到本机 IPv4，无法自动登录座位 2。");
        }

        var rdpPath = WriteSeat2RdpFile(host, userName);
        var mstsc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "mstsc.exe");
        var cmdkey = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmdkey.exe");
        if (!File.Exists(mstsc))
        {
            return (false, "找不到 mstsc.exe");
        }

        var launchSession = (int)WTSGetActiveConsoleSessionId();
        if (launchSession == 0 || launchSession == unchecked((int)0xFFFFFFFF))
        {
            return (false, "没有可用的控制台会话来启动自动登录。");
        }

        // CredWrite from LocalSystem lands in SYSTEM vault; mstsc needs the console user's vault.
        if (File.Exists(cmdkey))
        {
            var cmd =
                $"\"{cmdkey}\" /generic:TERMSRV/{host} /user:.\\{userName} /pass:{EscapeCmdArg(password)}";
            if (!LaunchInSession(launchSession, cmdkey, cmd, out var credErr))
            {
                return (false, $"写入用户凭据失败：{credErr}");
            }

            Thread.Sleep(400);
        }

        if (!LaunchInSession(launchSession, mstsc, $"\"{mstsc}\" \"{rdpPath}\"", out var launchErr))
        {
            return (false, $"启动远程桌面失败：{launchErr}");
        }

        SessionInfo? match = null;
        for (var i = 0; i < 60; i++)
        {
            Thread.Sleep(500);
            match = FindUserSession(userName);
            if (match is not null)
            {
                break;
            }
        }

        if (match is null)
        {
            return (false,
                $"已尝试用保存的密码自动登录 {userName}（RDP {host}），但未出现会话。请检查账户密码/远程桌面，或手动切换用户登录一次。");
        }

        // Give Winlogon/userinit a moment before we rearrange sessions.
        Thread.Sleep(1500);

        try
        {
            var consoleNow = (int)WTSGetActiveConsoleSessionId();
            var seat1Id = seat1Session?.SessionId ?? consoleBefore;
            if (seat1Id > 0 && consoleNow != seat1Id && match.SessionId != seat1Id)
            {
                if (WTSConnectSession((uint)seat1Id, (uint)consoleNow, "", true))
                {
                    _logger.LogInformation(
                        "Restored console to seat1 session {Seat1} (was {Console})",
                        seat1Id,
                        consoleNow);
                }
                else
                {
                    _logger.LogWarning(
                        "WTSConnectSession restore failed err={Error}",
                        Marshal.GetLastWin32Error());
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to restore console session after seat2 logon");
        }

        try
        {
            // Keep seat2 logged on but disconnected (FUS-style) so seat1 owns the console.
            WTSDisconnectSession(IntPtr.Zero, (uint)match.SessionId, false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "WTSDisconnectSession for seat2 failed (non-fatal)");
        }

        return (true, $"已自动登录 {userName}（会话 {match.SessionId}）");
    }

    private static bool EnsureRemoteDesktopEnabled(out string error)
    {
        error = "";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Terminal Server",
                writable: true);
            if (key is null)
            {
                error = "无法打开 Terminal Server 注册表键。";
                return false;
            }

            var deny = key.GetValue("fDenyTSConnections");
            if (deny is int i && i != 0)
            {
                key.SetValue("fDenyTSConnections", 0, RegistryValueKind.DWord);
            }

            using var winstations = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp",
                writable: true);
            winstations?.SetValue("UserAuthentication", 0, RegistryValueKind.DWord);

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "netsh",
                    Arguments = "advfirewall firewall set rule group=\"Remote Desktop\" new enable=Yes",
                    CreateNoWindow = true,
                    UseShellExecute = false
                })?.WaitForExit(5000);
            }
            catch
            {
                // continue
            }

            return true;
        }
        catch (Exception ex)
        {
            error = $"启用远程桌面失败：{ex.Message}";
            return false;
        }
    }

    private static string WriteSeat2RdpFile(string host, string userName)
    {
        var dir = Path.Combine(ConfigStore.ConfigDirectory, "rdp");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "seat2-autologon.rdp");
        var content =
            $"""
             screen mode id:i:2
             use multimon:i:0
             session bpp:i:32
             compression:i:1
             keyboardhook:i:2
             displayconnectionbar:i:0
             disable wallpaper:i:1
             disable full window drag:i:1
             allow font smoothing:i:0
             allow desktop composition:i:0
             redirectclipboard:i:0
             redirectprinters:i:0
             redirectcomports:i:0
             redirectsmartcards:i:0
             redirectwebauthn:i:0
             prompt for credentials:i:0
             prompt for credentials on client:i:0
             authentication level:i:0
             enablecredsspsupport:i:1
             negotiate security layer:i:1
             full address:s:{host}
             username:s:{userName}
             domain:s:.
             """;
        File.WriteAllText(path, content.Replace("\r\n", "\n").Replace("\n", "\r\n"), Encoding.Unicode);
        return path;
    }

    private static string EscapeCmdArg(string value)
    {
        // cmdkey /pass: — keep simple; quote if spaces/specials.
        if (value.IndexOfAny([' ', '"', '&', '|', '<', '>']) < 0)
        {
            return value;
        }

        return "\"" + value.Replace("\"", "\\\"") + "\"";
    }

    private SessionInfo? FindActiveConsoleSession()
    {
        var id = (int)WTSGetActiveConsoleSessionId();
        if (id <= 0 || id == unchecked((int)0xFFFFFFFF))
        {
            return null;
        }

        return QuerySessions().FirstOrDefault(s => s.SessionId == id);
    }

    private string EnsureAgentInstalled()
    {
        var sourceDir = AppContext.BaseDirectory;
        var sourceExe = Path.Combine(sourceDir, "ZiyeAster.SeatAgent.exe");
        if (!File.Exists(sourceExe))
        {
            return ResolveAgentPath();
        }

        var destDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ZiyeAster",
            "agent");
        Directory.CreateDirectory(destDir);

        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            var name = Path.GetFileName(file);
            if (name.StartsWith("ZiyeAster.", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                var dest = Path.Combine(destDir, name);
                try
                {
                    File.Copy(file, dest, overwrite: true);
                }
                catch (IOException ex)
                {
                    _logger.LogWarning(ex, "Could not refresh {File}; using existing copy if present", dest);
                }
            }
        }

        try
        {
            var info = new DirectoryInfo(destDir);
            var acl = info.GetAccessControl();
            acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                new System.Security.Principal.SecurityIdentifier(
                    System.Security.Principal.WellKnownSidType.BuiltinUsersSid, null),
                System.Security.AccessControl.FileSystemRights.ReadAndExecute,
                System.Security.AccessControl.InheritanceFlags.ContainerInherit |
                System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                System.Security.AccessControl.PropagationFlags.None,
                System.Security.AccessControl.AccessControlType.Allow));
            info.SetAccessControl(acl);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to set ACL on agent directory {Dir}", destDir);
        }

        return Path.Combine(destDir, "ZiyeAster.SeatAgent.exe");
    }

    private static string ResolveAgentPath()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "ZiyeAster.SeatAgent.exe"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "ZiyeAster",
                "agent",
                "ZiyeAster.SeatAgent.exe"),
        };
        return candidates.FirstOrDefault(File.Exists) ?? candidates[0];
    }

    private List<SessionInfo> QuerySessions()
    {
        var list = new List<SessionInfo>();
        if (!WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var ptr, out var count) || ptr == IntPtr.Zero)
        {
            _logger.LogWarning("WTSEnumerateSessions failed: {Error}", Marshal.GetLastWin32Error());
            return list;
        }

        try
        {
            var size = Marshal.SizeOf<WTS_SESSION_INFO>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WTS_SESSION_INFO>(ptr + (i * size));
                var user = QuerySessionString(info.SessionId, WtsInfoClass.WTSUserName) ?? "";
                list.Add(new SessionInfo(info.SessionId, user.Trim(), info.State));
            }
        }
        finally
        {
            WTSFreeMemory(ptr);
        }

        return list;
    }

    private static string? QuerySessionString(int sessionId, WtsInfoClass infoClass)
    {
        if (!WTSQuerySessionInformation(IntPtr.Zero, (uint)sessionId, infoClass, out var buffer, out _))
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(buffer);
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    private static string NormalizeUserName(string? userName)
    {
        if (string.IsNullOrWhiteSpace(userName))
        {
            return "";
        }

        var s = userName.Trim();
        var slash = s.LastIndexOfAny(['\\', '/']);
        return slash >= 0 ? s[(slash + 1)..] : s;
    }

    private static bool UserMatches(string sessionUser, string wanted)
    {
        if (string.IsNullOrWhiteSpace(sessionUser) || string.IsNullOrWhiteSpace(wanted))
        {
            return false;
        }

        return NormalizeUserName(sessionUser).Equals(wanted, StringComparison.OrdinalIgnoreCase);
    }

    private static string DescribeState(WtsConnectState state) => state switch
    {
        WtsConnectState.Active => "活动",
        WtsConnectState.Connected => "已连接",
        WtsConnectState.Disconnected => "已断开(切换用户)",
        _ => state.ToString()
    };

    private bool LaunchInSession(int sessionId, string exePath, string commandLine, out string error)
    {
        error = "";
        if (!WTSQueryUserToken((uint)sessionId, out var userToken))
        {
            error = $"WTSQueryUserToken failed: {Marshal.GetLastWin32Error()}";
            return false;
        }

        try
        {
            if (!DuplicateTokenEx(userToken, 0x10000000, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out var primary))
            {
                error = $"DuplicateTokenEx failed: {Marshal.GetLastWin32Error()}";
                return false;
            }

            IntPtr env = IntPtr.Zero;
            try
            {
                if (!CreateEnvironmentBlock(out env, primary, false))
                {
                    error = $"CreateEnvironmentBlock failed: {Marshal.GetLastWin32Error()}";
                    return false;
                }

                var si = new STARTUPINFO();
                si.cb = Marshal.SizeOf<STARTUPINFO>();
                si.lpDesktop = @"winsta0\default";
                var workDir = Path.GetDirectoryName(exePath);
                if (!CreateProcessAsUser(
                        primary,
                        exePath,
                        commandLine,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        false,
                        CreateUnicodeEnvironment,
                        env,
                        workDir,
                        ref si,
                        out var pi))
                {
                    error = $"CreateProcessAsUser failed: {Marshal.GetLastWin32Error()}";
                    return false;
                }

                CloseHandle(pi.hThread);
                CloseHandle(pi.hProcess);
                _logger.LogInformation("Started in session {SessionId}: {Cmd}", sessionId, commandLine);
                return true;
            }
            finally
            {
                if (env != IntPtr.Zero)
                {
                    DestroyEnvironmentBlock(env);
                }

                CloseHandle(primary);
            }
        }
        finally
        {
            CloseHandle(userToken);
        }
    }

    private sealed record SessionInfo(int SessionId, string UserName, WtsConnectState State);

    private const int SecurityImpersonation = 2;
    private const int TokenPrimary = 1;
    private const uint CreateUnicodeEnvironment = 0x00000400;

    private enum WtsInfoClass
    {
        WTSUserName = 5
    }

    private enum WtsConnectState
    {
        Active = 0,
        Connected = 1,
        ConnectQuery = 2,
        Shadow = 3,
        Disconnected = 4,
        Idle = 5,
        Listen = 6,
        Reset = 7,
        Down = 8,
        Init = 9
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WTS_SESSION_INFO
    {
        public int SessionId;
        public IntPtr pWinStationName;
        public WtsConnectState State;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSEnumerateSessions(
        IntPtr hServer, int reserved, int version, out IntPtr ppSessionInfo, out int pCount);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WTSQuerySessionInformation(
        IntPtr hServer, uint sessionId, WtsInfoClass wtsInfoClass, out IntPtr ppBuffer, out uint pBytesReturned);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr phToken);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSConnectSession(uint logonId, uint targetSessionId, string password, bool wait);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSDisconnectSession(IntPtr hServer, uint sessionId, bool wait);

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(out IntPtr lpEnvironment, IntPtr hToken, bool bInherit);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(
        IntPtr hExistingToken, uint dwDesiredAccess, IntPtr lpTokenAttributes,
        int impersonationLevel, int tokenType, out IntPtr phNewToken);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUser(
        IntPtr hToken, string? lpApplicationName, string lpCommandLine,
        IntPtr lpProcessAttributes, IntPtr lpThreadAttributes, bool bInheritHandles,
        uint dwCreationFlags, IntPtr lpEnvironment, string? lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
