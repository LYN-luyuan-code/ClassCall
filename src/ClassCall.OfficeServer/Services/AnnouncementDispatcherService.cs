using ClassCall.OfficeServer.Data;
using ClassCall.OfficeServer.Devices;
using ClassCall.OfficeServer.Events;
using ClassCall.OfficeServer.Models;
using ClassCall.Protocol;

namespace ClassCall.OfficeServer.Services;

public sealed class AnnouncementDispatcherService(
    AnnouncementDispatchQueue queue,
    OfficeStore store,
    DeviceSecretProtector secretProtector,
    ClassroomProtocolClient client,
    ServerIdentityProvider identity,
    ServerEventHub eventHub,
    ILogger<AnnouncementDispatcherService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var inFlight = new List<Task>();
        try
        {
            await RecoverOutboxAsync(inFlight, stoppingToken);
            await foreach (var item in queue.ReadAllAsync(stoppingToken))
            {
                await AddInFlightAsync(inFlight, item, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        try
        {
            await Task.WhenAll(inFlight);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task RecoverOutboxAsync(List<Task> inFlight, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var expired = await store.ExpireRecoverableTargetsAsync(now, cancellationToken);
        if (expired > 0)
        {
            logger.LogInformation("服务器启动时将 {Count} 个已过期的投递目标置为 expired。", expired);
        }

        var recoverable = await store.GetRecoverableAnnouncementsAsync(now, cancellationToken);
        foreach (var item in recoverable)
        {
            var devicesById = item.Devices.ToDictionary(device => device.Id, StringComparer.Ordinal);
            foreach (var missingTarget in item.Targets.Where(target =>
                         !devicesById.TryGetValue(target.DeviceId, out var device) ||
                         !device.IsPaired || string.IsNullOrWhiteSpace(device.ProtectedAccessToken)))
            {
                await SetStatusAsync(
                    item.Announcement.EventId,
                    missingTarget.DeviceId,
                    AnnouncementStates.Failed,
                    "服务器重启恢复时设备已删除或未配对。",
                    now,
                    cancellationToken);
            }

            var readyDevices = item.Devices
                .Where(device => device.IsPaired && !string.IsNullOrWhiteSpace(device.ProtectedAccessToken))
                .ToArray();
            if (readyDevices.Length > 0)
            {
                await AddInFlightAsync(
                    inFlight,
                    new QueuedAnnouncement(item.Announcement, readyDevices),
                    cancellationToken);
            }
        }

        if (recoverable.Count > 0)
        {
            logger.LogInformation("服务器启动时恢复了 {Count} 个未完成叫号事件。", recoverable.Count);
        }
    }

    private async Task AddInFlightAsync(
        List<Task> inFlight,
        QueuedAnnouncement item,
        CancellationToken cancellationToken)
    {
        inFlight.RemoveAll(task => task.IsCompleted);
        if (inFlight.Count >= 32)
        {
            await Task.WhenAny(inFlight);
            inFlight.RemoveAll(task => task.IsCompleted);
        }
        inFlight.Add(Task.WhenAll(item.Devices.Select(
            device => DeliverAsync(item.Announcement, device, cancellationToken))));
    }

    private async Task DeliverAsync(AnnouncementRecord announcement, DeviceRecord device, CancellationToken cancellationToken)
    {
        if (announcement.ExpiresAtUtc <= DateTimeOffset.UtcNow)
        {
            await SetStatusAsync(announcement.EventId, device.Id, "expired", "事件在投递前已过期。", DateTimeOffset.UtcNow, cancellationToken);
            return;
        }

        var lastState = "pending";
        try
        {
            if (string.IsNullOrWhiteSpace(device.ProtectedAccessToken))
            {
                throw new ClassroomProtocolException("办公室端没有此设备的配对密钥。", "missingToken");
            }
            var token = secretProtector.Unprotect(device.ProtectedAccessToken);
            var serverId = await identity.GetServerIdAsync(cancellationToken);
            await client.DeliverAsync(
                device,
                announcement,
                serverId,
                token,
                async (state, message, occurredAt, token) =>
                {
                    lastState = state;
                    await SetStatusAsync(announcement.EventId, device.Id, state, message, occurredAt, token);
                    await store.SetDeviceStatusAsync(device.Id, true, null, token);
                },
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            var error = DeviceManagementService.FriendlyError(exception);
            logger.LogWarning(exception, "事件 {EventId} 投递到 {DeviceName} 失败。", announcement.EventId, device.Name);
            if (lastState is AnnouncementStates.Accepted or AnnouncementStates.MaskShown or AnnouncementStates.OverlayShown)
            {
                await SetStatusAsync(announcement.EventId, device.Id, lastState, $"{error}（最后确认状态：{lastState}）", DateTimeOffset.UtcNow, cancellationToken);
            }
            else
            {
                await SetStatusAsync(announcement.EventId, device.Id, AnnouncementStates.Failed, error, DateTimeOffset.UtcNow, cancellationToken);
            }
            await store.SetDeviceStatusAsync(device.Id, false, error, cancellationToken);
        }
    }

    private async Task SetStatusAsync(
        string eventId,
        string deviceId,
        string status,
        string? message,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        if (await store.UpdateTargetStatusAsync(eventId, deviceId, status, message, occurredAt, cancellationToken))
        {
            eventHub.Publish("announcementStatus", new { eventId, deviceId, status, message, occurredAtUtc = occurredAt });
        }
    }
}
