using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace BubbyBeam.App.Calibration;

/// <summary>A home-network address of this PC the phone can reach.</summary>
public sealed record LanAddress(IPAddress Address, string InterfaceName, bool HasGateway, bool LooksVirtual)
{
    public override string ToString() => $"{Address}  ({InterfaceName})";

    /// <summary>Private IPv4 addresses of active adapters, best first (real adapter with a router, Wi-Fi/Ethernet).</summary>
    public static IReadOnlyList<LanAddress> Find()
    {
        // Automated tests bind to loopback so no firewall prompt appears and nothing is reachable from the network.
        var forced = Environment.GetEnvironmentVariable("BUBBYBEAM_CALIBRATION_ADDRESS");
        if (!string.IsNullOrWhiteSpace(forced) && IPAddress.TryParse(forced, out var f) && CertificateAuthority.IsPermitted(f))
            return [new LanAddress(f, "test override", false, false)];
        var list = new List<(LanAddress A, int Score)>();
        NetworkInterface[] nics;
        try { nics = NetworkInterface.GetAllNetworkInterfaces(); }
        catch (NetworkInformationException) { return Array.Empty<LanAddress>(); }
        foreach (var nic in nics)
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            IPInterfaceProperties props;
            try { props = nic.GetIPProperties(); } catch (NetworkInformationException) { continue; }
            bool gw = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
            string text = nic.Name + " " + nic.Description;
            bool virt = new[] { "Hyper-V", "vEthernet", "VirtualBox", "VMware", "WSL", "Virtual", "TAP", "VPN", "Bluetooth" }
                .Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase));
            foreach (var u in props.UnicastAddresses)
            {
                var ip = u.Address;
                if (ip.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ip) || !CertificateAuthority.IsPermitted(ip)) continue;
                bool linkLocal = ip.GetAddressBytes() is [169, 254, ..];
                int score = (gw ? 100 : 0) + (virt ? 0 : 50) + (linkLocal ? 0 : 20) +
                            (nic.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet ? 10 : 0);
                list.Add((new LanAddress(ip, nic.Name, gw, virt), score));
            }
        }
        return list.OrderByDescending(x => x.Score).Select(x => x.A).ToArray();
    }
}
