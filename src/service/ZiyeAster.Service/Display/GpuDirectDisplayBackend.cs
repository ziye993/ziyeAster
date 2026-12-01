using Microsoft.Extensions.Logging;
using ZiyeAster.Shared;
using ZiyeAster.Shared.Driver;

namespace ZiyeAster.Service.Display;

/// <summary>
/// GpuDirect path: talk to ZiyeAsterDisplayBind.
/// Phase 2: control plane only (PresentActive stays false until CAP_PRESENT_PATH).
/// </summary>
public sealed class GpuDirectDisplayBackend : ISeatDisplayBackend
{
    private readonly SeatSessionManager _sessions;
    private readonly ILogger _logger;
    private readonly DisplayBindClient _client = new();
    private string _health = "未启动";
    private bool _bindingRecorded;

    public GpuDirectDisplayBackend(SeatSessionManager sessions, ILogger logger)
    {
        _sessions = sessions;
        _logger = logger;
    }

    public SeatDisplayMode Mode => SeatDisplayMode.GpuDirect;

    public (bool Ok, string Message) Start(AppConfig config, int seat2SessionId, string? seat2Password)
    {
        _ = seat2Password;
        // Never start RDP on this path.
        _sessions.StopSeat2Display();

        if (!_client.IsOpen && !_client.TryOpen())
        {
            _health = "DisplayBind 未加载";
            return (false,
                "打不开 \\\\.\\ZiyeAsterDisplayBind。请先安装 ZiyeAsterDisplayBind 驱动（阶段2）。");
        }

        DisplayBindClient.DisplayBindVersion version;
        try
        {
            version = _client.GetVersion();
        }
        catch (Exception ex)
        {
            _health = "GET_VERSION 失败";
            _logger.LogWarning(ex, "DisplayBind GET_VERSION failed");
            return (false, $"DisplayBind GET_VERSION 失败：{ex.Message}");
        }

        if (!version.HasControlPlane)
        {
            _health = "无控制面能力";
            return (false, "DisplayBind 已加载但未声明 CAP_CONTROL_PLANE。");
        }

        var seat1Gdi = config.Seat1.DisplayDeviceName?.Trim() ?? "";
        var seat2Gdi = config.Seat2.DisplayDeviceName?.Trim() ?? "";
        ResolveTargetIds(config, out var seat1Target, out var seat2Target);

        var seat1Session = (uint)(FindSeat1SessionId() ?? 0);
        try
        {
            var result = _client.SetBinding(new DisplayBindClient.DisplayBindSetRequest(
                Enabled: true,
                Seat1TargetId: seat1Target,
                Seat2TargetId: seat2Target,
                Seat1SessionId: seat1Session,
                Seat2SessionId: (uint)seat2SessionId,
                Seat1GdiName: seat1Gdi,
                Seat2GdiName: seat2Gdi));

            _bindingRecorded = true;

            if (result.PresentActive && version.HasPresentPath)
            {
                _health = $"GPU绑定成功 v{version.Major}.{version.Minor}";
                return (true, $"GPU 直输已绑定副屏 {seat2Gdi}");
            }

            // Phase 2 expected path: control plane OK, present not hooked yet.
            _health =
                $"控制面已接通 v{version.Major}.{version.Minor}（Present 未实现）";
            _logger.LogInformation(
                "DisplayBind SET_BINDING recorded PresentActive={Present} Caps=0x{Caps:X}",
                result.PresentActive,
                version.Capabilities);
            return (false,
                "DisplayBind 控制面已就绪，Present 绑定尚未实现（阶段2：仅验证 IOCTL/状态记录）");
        }
        catch (Exception ex)
        {
            _health = "SET_BINDING 失败";
            _logger.LogWarning(ex, "DisplayBind SET_BINDING failed");
            return (false, $"DisplayBind SET_BINDING 失败：{ex.Message}");
        }
    }

    public void Stop()
    {
        try
        {
            if (_bindingRecorded || _client.IsOpen || _client.TryOpen())
            {
                _client.ClearBinding();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "DisplayBind CLEAR_BINDING failed");
        }
        finally
        {
            _bindingRecorded = false;
            _health = "已清除绑定";
            _sessions.StopSeat2Display();
        }
    }

    public string GetHealth() => _health;

    private static void ResolveTargetIds(AppConfig config, out uint seat1Target, out uint seat2Target)
    {
        seat1Target = 0;
        seat2Target = 1;
        var map = config.GpuDirect?.TargetMap;
        if (map is { Count: > 0 })
        {
            foreach (var entry in map)
            {
                if (entry.SeatId == 1)
                {
                    seat1Target = 0;
                }
                else if (entry.SeatId == 2)
                {
                    seat2Target = 1;
                }
            }
        }

        // Prefer stable ordering: target 0 = seat1 GDI, target 1 = seat2 GDI for Phase 2.
        _ = config;
    }

    private int? FindSeat1SessionId()
    {
        // Console session is seat1 in our MVP model.
        try
        {
            var id = NativeMethods.WTSGetActiveConsoleSessionId();
            if (id == 0 || id == 0xFFFFFFFF)
            {
                return null;
            }

            return unchecked((int)id);
        }
        catch
        {
            return null;
        }
    }

    private static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        public static extern uint WTSGetActiveConsoleSessionId();
    }
}
