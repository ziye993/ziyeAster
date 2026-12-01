using Microsoft.Extensions.Logging;
using ZiyeAster.Shared;

namespace ZiyeAster.Service.Display;

public sealed class RdpDisplayBackend : ISeatDisplayBackend
{
    private readonly SeatSessionManager _sessions;
    private readonly ILogger _logger;
    private bool _started;

    public RdpDisplayBackend(SeatSessionManager sessions, ILogger logger)
    {
        _sessions = sessions;
        _logger = logger;
    }

    public SeatDisplayMode Mode => SeatDisplayMode.Rdp;

    public (bool Ok, string Message) Start(AppConfig config, int seat2SessionId, string? seat2Password)
    {
        _ = seat2SessionId;
        var result = _sessions.StartSeat2Display(config, seat2Password);
        _started = result.Ok;
        if (!result.Ok)
        {
            _logger.LogWarning("RDP display backend failed: {Message}", result.Message);
        }

        return result;
    }

    public void Stop()
    {
        _sessions.StopSeat2Display();
        _started = false;
    }

    public string GetHealth() =>
        _started ? "RDP DisplayHost 运行中" : "RDP DisplayHost 未启动";
}
