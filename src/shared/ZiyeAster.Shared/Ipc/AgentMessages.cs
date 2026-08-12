namespace ZiyeAster.Shared.Ipc;

public sealed class AgentInputDto
{
    public byte SeatId { get; set; }
    public byte DeviceKind { get; set; }
    public byte[] Report { get; set; } = [];
}

public static class AgentPipeConstants
{
    public const string PipeName = "ZiyeAster.Agent";
}
