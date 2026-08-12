using System.Text;

namespace ZiyeAster.Shared;

/// <summary>
/// Must match the kernel hash in policy.c (FNV-1a expanded to 32 bytes).
/// </summary>
public static class InstanceIdHasher
{
    public static byte[] Hash(string instanceId)
    {
        // Match kernel: uppercase + NUL-terminated UTF-16LE (case-insensitive instance ids).
        var data = Encoding.Unicode.GetBytes(instanceId.ToUpperInvariant() + "\0");
        return HashBytes(data);
    }

    public static byte[] HashBytes(ReadOnlySpan<byte> data)
    {
        ulong[] lanes =
        [
            0xCBF29CE484222325UL,
            0x84222325CBF29CE4UL,
            0x9E3779B97F4A7C15UL,
            0xC6A4A7935BD1E995UL
        ];
        const ulong prime = 0x100000001B3UL;

        for (var i = 0; i < data.Length; i++)
        {
            for (uint lane = 0; lane < 4; lane++)
            {
                lanes[lane] ^= data[i] + (lane * 131u);
                lanes[lane] *= prime;
            }
        }

        var result = new byte[32];
        Buffer.BlockCopy(lanes, 0, result, 0, 32);
        return result;
    }
}
