using System.Net;
using ClassCall.OfficeServer.Models;

namespace ClassCall.OfficeServer.Services;

public static class AdminRequestGuard
{
    public static bool IsAllowed(HttpContext context) => GetError(context) is null;

    public static ApiError? GetError(HttpContext context)
    {
        if (!IsLoopback(context.Connection.RemoteIpAddress))
        {
            return new ApiError("localOnly", "管理接口只能在办公室主机本机访问。");
        }

        var host = context.Request.Host.Host;
        if (!IsLoopbackHost(host))
        {
            return new ApiError("invalidAdminHost", "管理请求的 Host 必须是 localhost 或回环 IP。");
        }

        var fetchSite = context.Request.Headers["Sec-Fetch-Site"].ToString();
        if (!string.IsNullOrWhiteSpace(fetchSite) &&
            !fetchSite.Equals("same-origin", StringComparison.OrdinalIgnoreCase) &&
            !fetchSite.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return new ApiError("crossSiteAdminRequest", "已拒绝跨站管理请求。");
        }

        var originHeader = context.Request.Headers.Origin.ToString();
        if (!string.IsNullOrWhiteSpace(originHeader))
        {
            if (!Uri.TryCreate(originHeader, UriKind.Absolute, out var origin) ||
                !IsLoopbackHost(origin.Host) ||
                !HostsEquivalent(origin.Host, context.Request.Host.Host) ||
                !origin.Scheme.Equals(context.Request.Scheme, StringComparison.OrdinalIgnoreCase) ||
                origin.AbsolutePath != "/" || !string.IsNullOrEmpty(origin.Query) ||
                !string.IsNullOrEmpty(origin.Fragment) || !string.IsNullOrEmpty(origin.UserInfo) ||
                NormalizePort(origin.Scheme, origin.IsDefaultPort ? null : origin.Port) !=
                NormalizePort(context.Request.Scheme, context.Request.Host.Port))
            {
                return new ApiError("invalidAdminOrigin", "管理请求必须来自当前本机页面。");
            }
        }
        return null;
    }

    private static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        return IPAddress.TryParse(host, out var address) && IsLoopback(address);
    }

    private static bool IsLoopback(IPAddress? address)
    {
        if (address is null) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return IPAddress.IsLoopback(address);
    }

    private static bool HostsEquivalent(string first, string second)
    {
        if (first.Equals(second, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return IPAddress.TryParse(first, out var firstAddress) &&
               IPAddress.TryParse(second, out var secondAddress) &&
               firstAddress.Equals(secondAddress);
    }

    private static int NormalizePort(string scheme, int? port) => port ??
        (scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ? 443 : 80);
}
