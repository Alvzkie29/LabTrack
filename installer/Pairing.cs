using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LabTrack.Setup;

internal record ServerPairing(string ServerUrl, string SyncKey, string CertificateSha256);
internal record LabOption(int LabId, string RoomCode, string Name)
{
    public override string ToString() => $"{RoomCode}  ·  {Name}";
}

internal static class PairingFile
{
    private static readonly byte[] Signature = Encoding.ASCII.GetBytes("LabTrackPair1");

    public static void Save(string path, ServerPairing pairing, string password)
    {
        if (password.Length < 12) throw new InvalidOperationException("Use a pairing password with at least 12 characters.");
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var payload = JsonSerializer.SerializeToUtf8Bytes(pairing);
        var encrypted = new byte[payload.Length];
        var tag = new byte[16];
        using var aes = CreateCipher(password, salt);
        aes.Encrypt(nonce, payload, encrypted, tag, Signature);
        File.WriteAllBytes(path, [.. Signature, .. salt, .. nonce, .. tag, .. encrypted]);
    }

    public static ServerPairing Open(string path, string password)
    {
        var size = new FileInfo(path).Length;
        var headerSize = Signature.Length + 44;
        if (size <= headerSize || size > 8192) throw new InvalidDataException("Select a LabTrack pairing file.");
        var input = File.ReadAllBytes(path).AsSpan();
        if (!input[..Signature.Length].SequenceEqual(Signature))
            throw new InvalidDataException("Select a LabTrack pairing file.");
        input = input[Signature.Length..];
        var payload = new byte[input.Length - 44];
        using var aes = CreateCipher(password, input[..16]);
        try { aes.Decrypt(input.Slice(16, 12), input[44..], input.Slice(28, 16), payload, Signature); }
        catch (CryptographicException) { throw new InvalidDataException("The pairing password is incorrect or the file is damaged."); }
        var pairing = JsonSerializer.Deserialize<ServerPairing>(payload);
        if (pairing is null || !Uri.TryCreate(pairing.ServerUrl, UriKind.Absolute, out var uri)
            || uri.Scheme != "https" || uri.AbsolutePath != "/" || uri.UserInfo.Length != 0
            || uri.Query.Length != 0 || uri.Fragment.Length != 0 || pairing.SyncKey?.Length != 64
            || pairing.CertificateSha256?.Length != 64)
            throw new InvalidDataException("The pairing file contains invalid server settings.");
        return pairing;
    }

    private static AesGcm CreateCipher(string password, ReadOnlySpan<byte> salt) =>
        new(Rfc2898DeriveBytes.Pbkdf2(password, salt, 310_000, HashAlgorithmName.SHA256, 32), 16);
}

internal static class LocalNetwork
{
    public static string[] Addresses()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                && n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
            .Select(n => n.GetIPProperties())
            .OrderByDescending(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork
                && !g.Address.Equals(IPAddress.Any)))
            .SelectMany(p => p.UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)
                && !(a.GetAddressBytes()[0] == 169 && a.GetAddressBytes()[1] == 254))
            .Select(a => a.ToString()).Distinct().ToArray();
    }

    /// <summary>False when the installed address no longer belongs to this computer, e.g. after a new DHCP lease.</summary>
    public static bool IsCurrent(string url)
    {
        var host = new Uri(url).Host;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            return true;
        var local = NetworkInterface.GetAllNetworkInterfaces().SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address).ToHashSet();
        if (IPAddress.TryParse(host, out var address)) return local.Contains(address);
        try
        {
            var lookup = Dns.GetHostAddressesAsync(host);
            // A slow lookup is not treated as a changed address.
            return !lookup.Wait(TimeSpan.FromSeconds(2)) || lookup.Result.Any(local.Contains);
        }
        catch (AggregateException) { return false; }
    }

    public static string HttpsUrl(string host, int port)
    {
        host = host.Trim();
        if (Uri.CheckHostName(host) is not (UriHostNameType.Dns or UriHostNameType.IPv4) || port is < 1 or > 65535)
            throw new InvalidOperationException("Enter a hostname or IPv4 address and a valid HTTPS port.");
        return new UriBuilder("https", host, port).Uri.AbsoluteUri;
    }
}
