using ClassCall.OfficeServer.Data;
using ClassCall.OfficeServer.Devices;
using ClassCall.OfficeServer.Events;
using ClassCall.OfficeServer.Models;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;

namespace ClassCall.OfficeServer.Services;

public sealed class DeviceManagementService(
    OfficeStore store,
    DeviceSecretProtector secretProtector,
    ClassroomProtocolClient client,
    ServerIdentityProvider identity,
    ServerEventHub eventHub)
{
    public async Task<DeviceRecord> PairAsync(
        DeviceRecord device,
        string pin,
        CancellationToken cancellationToken = default,
        bool useRemoteDeviceName = false)
    {
        var serverId = await identity.GetServerIdAsync(cancellationToken);
        var pairing = await client.PairAsync(device, pin, serverId, identity.ServerName, cancellationToken);
        var persisted = await store.SetDevicePairingAsync(
            device.Id,
            pairing.DeviceId,
            pairing.DeviceName,
            pairing.CertificateFingerprint,
            secretProtector.Protect(pairing.AccessToken),
            cancellationToken,
            replaceNameWithRemote: useRemoteDeviceName);
        foreach (var removedId in persisted.RemovedDuplicateDeviceIds)
        {
            eventHub.Publish("deviceDeleted", new { id = removedId, reason = "replacedByRepair" });
        }
        var updated = persisted.Device;
        eventHub.Publish("deviceChanged", updated.ToPublicDto());
        return updated;
    }

    public async Task<DeviceRecord> ProbeAsync(DeviceRecord device, CancellationToken cancellationToken = default)
    {
        if (!device.IsPaired || string.IsNullOrWhiteSpace(device.ProtectedAccessToken))
        {
            throw new ClassroomProtocolException("设备尚未配对。", "notPaired");
        }
        try
        {
            var token = secretProtector.Unprotect(device.ProtectedAccessToken);
            var serverId = await identity.GetServerIdAsync(cancellationToken);
            _ = await client.ProbeAsync(device, serverId, token, cancellationToken);
            await store.SetDeviceStatusAsync(device.Id, true, null, cancellationToken);
        }
        catch (Exception exception)
        {
            await store.SetDeviceStatusAsync(device.Id, false, FriendlyError(exception), cancellationToken);
            throw;
        }
        var updated = (await store.GetDeviceAsync(device.Id, cancellationToken))!;
        eventHub.Publish("deviceChanged", updated.ToPublicDto());
        return updated;
    }

    public async Task<bool> ForgetLocalAsync(DeviceRecord device, CancellationToken cancellationToken = default)
    {
        var changed = await store.RevokeDeviceAsync(device.Id, cancellationToken);
        if (changed)
        {
            var updated = await store.GetDeviceAsync(device.Id, cancellationToken);
            if (updated is not null)
            {
                eventHub.Publish("deviceChanged", updated.ToPublicDto());
            }
        }
        return changed;
    }

    public async Task<bool> RevokeAsync(DeviceRecord device, CancellationToken cancellationToken = default)
    {
        if (device.IsPaired && !string.IsNullOrWhiteSpace(device.ProtectedAccessToken))
        {
            try
            {
                var token = secretProtector.Unprotect(device.ProtectedAccessToken);
                var serverId = await identity.GetServerIdAsync(cancellationToken);
                await client.RevokeAsync(device, serverId, token, cancellationToken);
            }
            catch (ClassroomProtocolException exception) when (
                string.Equals(exception.Code, ClassCall.Protocol.ErrorCodes.Unauthorized, StringComparison.Ordinal))
            {
                // The classroom no longer accepts this token, which is equivalent to a
                // successful remote revoke. Network/TLS failures are intentionally not swallowed.
            }
        }
        return await ForgetLocalAsync(device, cancellationToken);
    }

    internal static string FriendlyError(Exception exception) => exception switch
    {
        ClassroomProtocolException protocol => protocol.Message,
        OperationCanceledException => "操作已取消或超时。",
        SocketException => "无法连接教室端，请检查 IP、端口和防火墙。",
        AuthenticationException => "教室端 TLS 身份验证失败。",
        IOException => "与教室端的网络连接已中断。",
        CryptographicException => "无法读取本机保存的设备密钥。",
        _ => exception.Message.Length <= 240 ? exception.Message : exception.Message[..240]
    };
}

public static class DeviceRecordExtensions
{
    public static DevicePublicDto ToPublicDto(this DeviceRecord device) => new(
        device.Id,
        device.Name,
        device.Host,
        device.Port,
        device.IsPaired,
        device.IsOnline,
        device.LastSeenUtc,
        device.LastError,
        device.SortOrder,
        device.RemoteDeviceId);
}
