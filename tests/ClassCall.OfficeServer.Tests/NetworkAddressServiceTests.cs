using System.Net;
using ClassCall.OfficeServer.Services;

namespace ClassCall.OfficeServer.Tests;

public sealed class NetworkAddressServiceTests
{
    [Theory]
    [InlineData("192.168.10.20", true)]
    [InlineData("10.20.30.40", true)]
    [InlineData("172.20.1.2", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("169.254.1.2", false)]
    [InlineData("100.100.1.2", false)]
    [InlineData("198.18.1.2", false)]
    [InlineData("198.19.255.1", false)]
    [InlineData("192.0.2.10", false)]
    [InlineData("203.0.113.10", false)]
    public void FiltersAddressesThatShouldNotBeAdvertisedToLanUsers(string value, bool expected)
    {
        Assert.Equal(expected, NetworkAddressService.IsUsableLanAddress(IPAddress.Parse(value)));
    }
}
