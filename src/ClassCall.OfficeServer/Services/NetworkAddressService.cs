using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ClassCall.OfficeServer.Options;
using Microsoft.Extensions.Options;

namespace ClassCall.OfficeServer.Services;

public sealed class NetworkAddressService(IOptions<OfficeServerOptions> options)
{
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;

    public DateTimeOffset StartedAt => _startedAt;

    public IReadOnlyList<string> GetLanUrls()
    {
        var configured = options.Value.ResolveListenAddress();
        if (IPAddress.IsLoopback(configured))
        {
            return [$"http://127.0.0.1:{options.Value.Port}"];
        }
        if (!configured.Equals(IPAddress.Any) && !configured.Equals(IPAddress.IPv6Any))
        {
            return configured.AddressFamily == AddressFamily.InterNetwork && IsUsableLanAddress(configured)
                ? [$"http://{configured}:{options.Value.Port}"]
                : [];
        }

        var addresses = new HashSet<IPAddress>();
        foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (!IsCandidateNetworkInterface(networkInterface))
            {
                continue;
            }
            try
            {
                foreach (var unicast in networkInterface.GetIPProperties().UnicastAddresses)
                {
                    var address = unicast.Address;
                    if (address.AddressFamily == AddressFamily.InterNetwork && IsUsableLanAddress(address))
                    {
                        addresses.Add(address);
                    }
                }
            }
            catch (NetworkInformationException)
            {
                // An interface can disappear between enumeration and reading its addresses.
            }
        }

        return addresses
            .OrderBy(address => address.ToString(), StringComparer.Ordinal)
            .Select(address => $"http://{address}:{options.Value.Port}")
            .ToArray();
    }

    public static bool IsUsableLanAddress(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address))
        {
            return false;
        }
        var bytes = address.GetAddressBytes();
        if (bytes[0] is 0 or 127 || bytes[0] >= 224)
        {
            return false;
        }

        return !(
            (bytes[0] == 169 && bytes[1] == 254) ||              // IPv4 link-local
            (bytes[0] == 100 && bytes[1] is >= 64 and <= 127) || // shared/CGNAT, commonly overlay VPN
            (bytes[0] == 192 && bytes[1] == 0 && bytes[2] is 0 or 2) ||
            (bytes[0] == 198 && bytes[1] is 18 or 19) ||         // RFC 2544 benchmark range
            (bytes[0] == 198 && bytes[1] == 51 && bytes[2] == 100) ||
            (bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113));
    }

    private static bool IsCandidateNetworkInterface(NetworkInterface networkInterface)
    {
        if (networkInterface.OperationalStatus != OperationalStatus.Up ||
            networkInterface.NetworkInterfaceType is NetworkInterfaceType.Loopback
                or NetworkInterfaceType.Tunnel
                or NetworkInterfaceType.Ppp)
        {
            return false;
        }

        var interfaceName = networkInterface.Name.ToLowerInvariant();
        if (interfaceName.StartsWith("utun", StringComparison.Ordinal) ||
            interfaceName.StartsWith("tun", StringComparison.Ordinal) ||
            interfaceName.StartsWith("tap", StringComparison.Ordinal))
        {
            return false;
        }

        var identity = $"{interfaceName} {networkInterface.Description}".ToLowerInvariant();
        string[] virtualMarkers =
        [
            "vpn", "virtual", "vmnet", "vmware",
            "vbox", "hyper-v", "docker", "wsl", "tailscale", "zerotier", "loopback"
        ];
        return virtualMarkers.All(marker => !identity.Contains(marker, StringComparison.Ordinal));
    }
}
