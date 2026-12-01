using Microsoft.Extensions.Logging;
using ZiyeAster.Shared;

namespace ZiyeAster.Service.Display;

public static class SeatDisplayBackendFactory
{
    public static ISeatDisplayBackend Create(
        SeatDisplayMode mode,
        SeatSessionManager sessions,
        ILogger logger) =>
        mode switch
        {
            SeatDisplayMode.Rdp => new RdpDisplayBackend(sessions, logger),
            _ => new GpuDirectDisplayBackend(sessions, logger)
        };
}
