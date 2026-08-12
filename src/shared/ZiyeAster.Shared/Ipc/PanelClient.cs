using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace ZiyeAster.Shared.Ipc;

public sealed class PanelClient : IDisposable
{
    private readonly NamedPipeClientStream _pipe;

    public PanelClient()
    {
        _pipe = new NamedPipeClientStream(".", IpcConstants.PipeName, PipeDirection.InOut);
    }

    public async Task ConnectAsync(int timeoutMs = 3000, CancellationToken ct = default)
    {
        await _pipe.ConnectAsync(timeoutMs, ct).ConfigureAwait(false);
        _pipe.ReadMode = PipeTransmissionMode.Byte;
    }

    public async Task<IpcResponse> SendAsync(IpcRequest request, CancellationToken ct = default)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(request, IpcJson.Options);
        var length = BitConverter.GetBytes(payload.Length);
        await _pipe.WriteAsync(length, ct).ConfigureAwait(false);
        await _pipe.WriteAsync(payload, ct).ConfigureAwait(false);
        await _pipe.FlushAsync(ct).ConfigureAwait(false);

        var lenBuf = new byte[4];
        await ReadExactAsync(_pipe, lenBuf, ct).ConfigureAwait(false);
        var respLen = BitConverter.ToInt32(lenBuf, 0);
        if (respLen is < 0 or > 8_000_000)
        {
            throw new InvalidDataException("Invalid IPC response length.");
        }

        var respBuf = new byte[respLen];
        await ReadExactAsync(_pipe, respBuf, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<IpcResponse>(respBuf, IpcJson.Options)
               ?? new IpcResponse { Ok = false, Error = "Empty response" };
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct)
                .ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException();
            }

            offset += read;
        }
    }

    public void Dispose() => _pipe.Dispose();
}
