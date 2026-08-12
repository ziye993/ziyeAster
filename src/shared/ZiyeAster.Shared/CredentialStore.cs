using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ZiyeAster.Shared;

/// <summary>
/// Seat passwords for auto-logon. Stored under ProgramData, DPAPI LocalMachine
/// (readable by LocalSystem service and elevated admins on this PC only).
/// </summary>
public static class CredentialStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static string StorePath =>
        Path.Combine(ConfigStore.ConfigDirectory, "credentials.dpapi");

    public static void SavePassword(string userName, string password)
    {
        if (string.IsNullOrWhiteSpace(userName))
        {
            throw new ArgumentException("userName required", nameof(userName));
        }

        Directory.CreateDirectory(ConfigStore.ConfigDirectory);
        var store = LoadRaw();
        var key = NormalizeUser(userName);
        store.Users[key] = Protect(password ?? "");
        var json = JsonSerializer.Serialize(store, JsonOptions);
        var bytes = Encoding.UTF8.GetBytes(json);
        File.WriteAllBytes(StorePath, bytes);
    }

    public static string? TryGetPassword(string userName)
    {
        if (string.IsNullOrWhiteSpace(userName))
        {
            return null;
        }

        var store = LoadRaw();
        if (!store.Users.TryGetValue(NormalizeUser(userName), out var protectedB64) ||
            string.IsNullOrWhiteSpace(protectedB64))
        {
            return null;
        }

        try
        {
            return Unprotect(protectedB64);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// One-time seed from plaintext file written by Install-Service (ACL: SYSTEM/Admin).
    /// File is deleted after import.
    /// </summary>
    public static void ImportPlaintextSeedIfPresent()
    {
        var seedPath = Path.Combine(ConfigStore.ConfigDirectory, "seat2.password.seed");
        if (!File.Exists(seedPath))
        {
            return;
        }

        try
        {
            var lines = File.ReadAllLines(seedPath, Encoding.UTF8)
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith('#'))
                .ToArray();
            // Format: username\npassword  OR  username=password
            string user;
            string pass;
            if (lines.Length >= 2)
            {
                user = lines[0];
                pass = lines[1];
            }
            else if (lines.Length == 1 && lines[0].Contains('='))
            {
                var parts = lines[0].Split('=', 2);
                user = parts[0].Trim();
                pass = parts[1].Trim();
            }
            else
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(user) && pass is not null)
            {
                SavePassword(user, pass);
            }
        }
        finally
        {
            try { File.Delete(seedPath); } catch { /* ignore */ }
        }
    }

    public static string? TryGetLocalIPv4()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback)
            {
                continue;
            }

            var props = ni.GetIPProperties();
            foreach (var addr in props.UnicastAddresses)
            {
                if (addr.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                    !System.Net.IPAddress.IsLoopback(addr.Address))
                {
                    return addr.Address.ToString();
                }
            }
        }

        return null;
    }

    private static CredentialFile LoadRaw()
    {
        Directory.CreateDirectory(ConfigStore.ConfigDirectory);
        if (!File.Exists(StorePath))
        {
            return new CredentialFile();
        }

        try
        {
            var json = File.ReadAllText(StorePath, Encoding.UTF8);
            return JsonSerializer.Deserialize<CredentialFile>(json, JsonOptions) ?? new CredentialFile();
        }
        catch
        {
            return new CredentialFile();
        }
    }

    private static string Protect(string plaintext)
    {
        var data = Encoding.UTF8.GetBytes(plaintext);
        var protectedBytes = ProtectedData.Protect(data, optionalEntropy: null, DataProtectionScope.LocalMachine);
        return Convert.ToBase64String(protectedBytes);
    }

    private static string Unprotect(string protectedB64)
    {
        var protectedBytes = Convert.FromBase64String(protectedB64);
        var data = ProtectedData.Unprotect(protectedBytes, optionalEntropy: null, DataProtectionScope.LocalMachine);
        return Encoding.UTF8.GetString(data);
    }

    private static string NormalizeUser(string userName)
    {
        var s = userName.Trim();
        var slash = s.LastIndexOfAny(['\\', '/']);
        return (slash >= 0 ? s[(slash + 1)..] : s).ToLowerInvariant();
    }

    private sealed class CredentialFile
    {
        public Dictionary<string, string> Users { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
