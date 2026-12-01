using ZiyeAster.Shared;

namespace ZiyeAster.Service.Display;

public interface ISeatDisplayBackend
{
    SeatDisplayMode Mode { get; }

    (bool Ok, string Message) Start(AppConfig config, int seat2SessionId, string? seat2Password);

    void Stop();

    string GetHealth();
}
