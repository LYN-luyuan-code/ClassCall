using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ClassCall.ClassroomPlugin.Services;

public static class NetworkAddressProvider
{
    public static string[] GetLocalAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(network => network.OperationalStatus == OperationalStatus.Up &&
                                  network.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(network => network.GetIPProperties().UnicastAddresses)
                .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork &&
                                  !IPAddress.IsLoopback(address.Address) &&
                                  !address.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                .Select(address => address.Address.ToString())
                .Distinct(StringComparer.Ordinal)
                .OrderBy(address => address, StringComparer.Ordinal)
                .ToArray();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }
}
