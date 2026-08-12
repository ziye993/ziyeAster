using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json;
using ZiyeAster.Shared.Driver;
using ZiyeAster.Shared.Ipc;

namespace ZiyeAster.Service;

public sealed class AgentIpcServer
{
    private readonly ConcurrentDictionary<Guid, NamedPipeServerStream> _clients = new();
    private readonly ILogger<AgentIpcServer> _logger;

    public AgentIpcServer(ILogger<AgentIpcServer> logger)
    {
        _logger = logger;
    }

    public int ConnectedCount => _clients.Count(kv => kv.Value.IsConnected);

    public bool HasConnectedAgent => ConnectedCount > 0;

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var pipe = PipeSecurityFactory.CreateServer(
                AgentPipeConstants.PipeName,
                PipeDirection.Out,
                NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);

            try
            {
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var id = Guid.NewGuid();
                _clients[id] = pipe;
                _logger.LogInformation("SeatAgent connected {Id}", id);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        while (pipe.IsConnected && !ct.IsCancellationRequested)
                        {
                            await Task.Delay(1000, ct).ConfigureAwait(false);
                        }
                    }
                    catch
                    {
                        // ignore
                    }
                    finally
                    {
                        _clients.TryRemove(id, out _);
                        await pipe.DisposeAsync();
                    }
                }, ct);
            }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync();
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Agent pipe accept failed");
                await pipe.DisposeAsync();
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }
    }

    public async Task BroadcastInputAsync(DriverClient.InputEvent evt, CancellationToken ct)
    {
        var dto = new AgentInputDto
        {
            SeatId = evt.SeatId,
            DeviceKind = evt.DeviceKind,
            Report = evt.Report
        };
        var payload = JsonSerializer.SerializeToUtf8Bytes(dto);
        var frame = new byte[4 + payload.Length];
        BitConverter.TryWriteBytes(frame.AsSpan(0, 4), payload.Length);
        Buffer.BlockCopy(payload, 0, frame, 4, payload.Length);

        foreach (var kv in _clients.ToArray())
        {
            try
            {
                if (!kv.Value.IsConnected)
                {
                    _clients.TryRemove(kv.Key, out _);
                    continue;
                }

                await kv.Value.WriteAsync(frame, ct).ConfigureAwait(false);
                await kv.Value.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Dropping agent client {Id}", kv.Key);
                _clients.TryRemove(kv.Key, out _);
            }
        }
    }
}
