using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using TreeckoRemote.Core.Security;

namespace TreeckoRemote.Agent.Services;

/// <summary>A local address a phone on the same network can use, with the adapter it belongs to.</summary>
public sealed record LanAddress(IPAddress Address, string Adapter, bool HasGateway)
{
    public string Url(int port) => $"https://{Address}:{port}";
}

/// <summary>Finds this PC's addresses on the local network (Wi-Fi or Ethernet).</summary>
public static class LanAddresses
{
    /// <summary>
    /// Private IPv4 addresses of adapters that are up, best first: adapters with a default gateway
    /// (the home router) before virtual ones (Hyper-V, WSL, VPNs), Wi-Fi and Ethernet before others.
    /// Tailscale addresses (100.64.0.0/10) are left out; Tailscale has its own HTTPS address.
    /// </summary>
    public static IReadOnlyList<LanAddress> Find()
    {
        var found = new List<(LanAddress Address, int Rank)>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            IPInterfaceProperties props;
            try { props = nic.GetIPProperties(); } catch (NetworkInformationException) { continue; }
            bool gateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
            bool physical = nic.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet;
            foreach (var u in props.UnicastAddresses)
            {
                var a = u.Address;
                if (a.AddressFamily != AddressFamily.InterNetwork || !LocalNetwork.IsPrivateAddress(a) || IPAddress.IsLoopback(a)) continue;
                var b = a.GetAddressBytes();
                if (b[0] == 100 || b[0] == 169) continue; // Tailscale/CGNAT and link-local (no DHCP)
                int rank = (gateway ? 0 : 10) + (physical ? 0 : 1) + (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 0 : 1);
                found.Add((new LanAddress(a, nic.Name, gateway), rank));
            }
        }
        return found.OrderBy(f => f.Rank).Select(f => f.Address).ToList();
    }
}
