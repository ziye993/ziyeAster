using System.IO.Pipes;
using System.Text.Json;
using ZiyeAster.Shared;
using ZiyeAster.Shared.Ipc;

namespace ZiyeAster.Service;

public sealed class PanelPipeHostedService : BackgroundService
{
    private readonly MultiseatOrchestrator _orchestrator;
    private readonly ILogger<PanelPipeHostedService> _logger;

    public PanelPipeHostedService(MultiseatOrchestrator orchestrator, ILogger<PanelPipeHostedService> logger)
    {
        _orchestrator = orchestrator;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Panel IPC listening on pipe {Pipe}", IpcConstants.PipeName);
        while (!stoppingToken.IsCancellationRequested)
        {
            var pipe = PipeSecurityFactory.CreateServer(
                IpcConstants.PipeName,
                PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);

            try
            {
                await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
                await HandleClientAsync(pipe, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync();
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Panel pipe session failed");
                await pipe.DisposeAsync();
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using (pipe)
        {
            while (pipe.IsConnected && !ct.IsCancellationRequested)
            {
                var lenBuf = new byte[4];
                if (!await ReadExactAsync(pipe, lenBuf, ct).ConfigureAwait(false))
                {
                    break;
                }

                var len = BitConverter.ToInt32(lenBuf, 0);
                if (len is < 0 or > 8_000_000)
                {
                    break;
                }

                var payload = new byte[len];
                if (!await ReadExactAsync(pipe, payload, ct).ConfigureAwait(false))
                {
                    break;
                }

                var request = JsonSerializer.Deserialize<IpcRequest>(payload, IpcJson.Options)
                              ?? new IpcRequest();
                var response = Dispatch(request);
                var respBytes = JsonSerializer.SerializeToUtf8Bytes(response, IpcJson.Options);
                var header = BitConverter.GetBytes(respBytes.Length);
                await pipe.WriteAsync(header, ct).ConfigureAwait(false);
                await pipe.WriteAsync(respBytes, ct).ConfigureAwait(false);
                await pipe.FlushAsync(ct).ConfigureAwait(false);
            }
        }
    }

    private IpcResponse Dispatch(IpcRequest request)
    {
        try
        {
            switch (request.Type)
            {
                case IpcRequestType.GetStatus:
                    return new IpcResponse { Ok = true, Status = _orchestrator.GetStatus() };
                case IpcRequestType.Enable:
                    if (request.Config is not null)
                    {
                        _orchestrator.SaveConfig(request.Config);
                    }

                    return new IpcResponse { Ok = true, Status = _orchestrator.Enable() };
                case IpcRequestType.Disable:
                    return new IpcResponse { Ok = true, Status = _orchestrator.Disable() };
                case IpcRequestType.GetConfig:
                    return new IpcResponse { Ok = true, Config = _orchestrator.GetConfig() };
                case IpcRequestType.SaveConfig:
                case IpcRequestType.ApplyAssignments:
                    if (request.Config is null)
                    {
                        return new IpcResponse { Ok = false, Error = "缺少配置" };
                    }

                    _orchestrator.SaveConfig(request.Config);
                    return new IpcResponse
                    {
                        Ok = true,
                        Config = request.Config,
                        Status = _orchestrator.GetStatus()
                    };
                case IpcRequestType.ListDevices:
                    return new IpcResponse
                    {
                        Ok = true,
                        Devices = HardwareEnumerator.ListAssignableDevices().ToList()
                    };
                case IpcRequestType.ListDisplays:
                    return new IpcResponse
                    {
                        Ok = true,
                        Displays = HardwareEnumerator.ListDisplays().ToList()
                    };
                default:
                    return new IpcResponse { Ok = false, Error = "未知请求" };
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "IPC dispatch failed for {Type}", request.Type);
            return new IpcResponse { Ok = false, Error = ex.Message, Status = _orchestrator.GetStatus() };
        }
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct)
                .ConfigureAwait(false);
            if (read == 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }
}
