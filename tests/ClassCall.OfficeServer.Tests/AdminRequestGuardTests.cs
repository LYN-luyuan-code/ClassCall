using System.Net;
using ClassCall.OfficeServer.Services;
using Microsoft.AspNetCore.Http;

namespace ClassCall.OfficeServer.Tests;

public sealed class AdminRequestGuardTests
{
    [Fact]
    public void AllowsSameOriginLocalhostRequests()
    {
        var context = CreateContext(IPAddress.Loopback, "localhost:5274");
        context.Request.Headers.Origin = "http://localhost:5274";
        context.Request.Headers["Sec-Fetch-Site"] = "same-origin";

        Assert.Null(AdminRequestGuard.GetError(context));
    }

    [Fact]
    public void RejectsDnsRebindingHostEvenWhenTheTcpPeerIsLoopback()
    {
        var context = CreateContext(IPAddress.Loopback, "attacker.example:5274");

        Assert.Equal("invalidAdminHost", AdminRequestGuard.GetError(context)?.Code);
    }

    [Fact]
    public void RejectsCrossSiteFetchMetadataAndOrigin()
    {
        var crossSite = CreateContext(IPAddress.Loopback, "localhost:5274");
        crossSite.Request.Headers["Sec-Fetch-Site"] = "cross-site";
        Assert.Equal("crossSiteAdminRequest", AdminRequestGuard.GetError(crossSite)?.Code);

        var crossOrigin = CreateContext(IPAddress.Loopback, "localhost:5274");
        crossOrigin.Request.Headers.Origin = "http://127.0.0.1:5274";
        Assert.Equal("invalidAdminOrigin", AdminRequestGuard.GetError(crossOrigin)?.Code);
    }

    [Fact]
    public void RejectsNonLoopbackTcpPeers()
    {
        var context = CreateContext(IPAddress.Parse("192.168.1.20"), "localhost:5274");
        Assert.Equal("localOnly", AdminRequestGuard.GetError(context)?.Code);
    }

    private static DefaultHttpContext CreateContext(IPAddress remoteAddress, string host)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = remoteAddress;
        context.Request.Scheme = "http";
        context.Request.Host = HostString.FromUriComponent(host);
        return context;
    }
}
