using System.Text.Json;

namespace ZiyeAster.Shared.Ipc;

public static class IpcConstants
{
    public const string PipeName = "ZiyeAster.Service";
}

public enum IpcRequestType
{
    GetStatus = 1,
    Enable = 2,
    Disable = 3,
    GetConfig = 4,
    SaveConfig = 5,
    ListDevices = 6,
    ListDisplays = 7,
    ApplyAssignments = 8
}

public sealed class IpcRequest
{
    public IpcRequestType Type { get; set; }
    public AppConfig? Config { get; set; }
}

public sealed class ServiceStatus
{
    public bool Enabled { get; set; }
    public bool DriverPresent { get; set; }
    public string Message { get; set; } = "";
    public int? Seat2SessionId { get; set; }
    public string DriverVersion { get; set; } = "";
}

public sealed class IpcResponse
{
    public bool Ok { get; set; }
    public string Error { get; set; } = "";
    public ServiceStatus? Status { get; set; }
    public AppConfig? Config { get; set; }
    public List<InputDeviceInfo>? Devices { get; set; }
    public List<DisplayInfo>? Displays { get; set; }
}

public static class IpcJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };
}
