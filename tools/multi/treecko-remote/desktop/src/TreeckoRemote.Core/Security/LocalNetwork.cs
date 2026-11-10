using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace TreeckoRemote.Core.Security;

/// <summary>
/// Same-Wi-Fi mode. The agent serves HTTPS on the local network with its own self-signed
/// certificate. Phones pin that certificate's SHA-256 fingerprint, taken from the QR code on the
/// PC or confirmed by comparing the security code, so no outside certificate authority is needed.
/// </summary>
public static class LocalNetwork
{
    public const int DefaultPort = 47801;

    /// <summary>
    /// Addresses that can be on the same home network: loopback, private IPv4 ranges, link-local,
    /// carrier-grade NAT (also used by Tailscale), and IPv6 unique-local or link-local.
    /// </summary>
    public static bool IsPrivateAddress(IPAddress? address)
    {
        if (address is null) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = address.GetAddressBytes();
            return (b[0] & 0xFE) == 0xFC              // fc00::/7 unique local
                || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80); // fe80::/10 link local
        }
        return false;
    }

    /// <summary>Whether a request that arrived on the same-Wi-Fi port may be served.</summary>
    public static bool Allows(bool enabled, IPAddress? remote) => enabled && IsPrivateAddress(remote);

    /// <summary>Lowercase hex SHA-256 of the certificate's DER bytes.</summary>
    public static string Fingerprint(byte[] certificateDer) => Convert.ToHexStringLower(SHA256.HashData(certificateDer));

    /// <summary>
    /// The security code people compare on the PC and the phone: the first 64 bits of the
    /// fingerprint as four groups, e.g. "3F2A-91C0-7D4E-B815". The Android app shows the same.
    /// </summary>
    public static string SecurityCode(string fingerprint)
    {
        var hex = fingerprint.ToUpperInvariant();
        if (hex.Length < 16) throw new ArgumentException("Fingerprint too short.", nameof(fingerprint));
        return $"{hex[..4]}-{hex[4..8]}-{hex[8..12]}-{hex[12..16]}";
    }

    /// <summary>The QR code payload the Android app understands.</summary>
    public static string ConnectUri(string url, string fingerprint, string desktopName) =>
        "treecko://connect?url=" + Uri.EscapeDataString(url)
        + "&fp=" + fingerprint
        + "&name=" + Uri.EscapeDataString(desktopName);
}
