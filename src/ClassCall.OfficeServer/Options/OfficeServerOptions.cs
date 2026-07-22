using System.Net;

namespace ClassCall.OfficeServer.Options;

public sealed class OfficeServerOptions
{
    public const string SectionName = "OfficeServer";

    public string ListenAddress { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 5274;
    public string ServerName { get; set; } = "ClassCall 办公室主机";
    public string DataDirectory { get; set; } = string.Empty;
    public int DeviceConnectTimeoutSeconds { get; set; } = 5;
    public int DeviceResponseTimeoutSeconds { get; set; } = 15;
    public int TerminalReceiptTimeoutSeconds { get; set; } = 180;
    public int ProbeIntervalSeconds { get; set; } = 20;
    public int DefaultExpirySeconds { get; set; } = 300;
    public int MaxAnnouncementLength { get; set; } = 1000;

    public IPAddress ResolveListenAddress() => ListenAddress.Trim() switch
    {
        "*" or "+" or "0.0.0.0" => IPAddress.Any,
        "::" => IPAddress.IPv6Any,
        "localhost" => IPAddress.Loopback,
        var value when IPAddress.TryParse(value, out var address) => address,
        _ => throw new InvalidOperationException($"OfficeServer:ListenAddress 不是有效 IP 地址: {ListenAddress}")
    };

    public string ResolveDataDirectory(string contentRoot)
    {
        if (!string.IsNullOrWhiteSpace(DataDirectory))
        {
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(DataDirectory));
        }

        if (OperatingSystem.IsWindows())
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(root, "ClassCall", "OfficeServer");
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".classcall", "office-server");
    }
}
