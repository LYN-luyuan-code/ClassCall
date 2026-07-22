using ClassCall.OfficeServer.Data;
using ClassCall.OfficeServer.Models;
using ClassCall.OfficeServer.Options;
using Microsoft.Extensions.Options;

namespace ClassCall.OfficeServer.Services;

public sealed class DeviceMonitorService(
    OfficeStore store,
    DeviceManagementService devices,
    IOptions<OfficeServerOptions> options,
    ILogger<DeviceMonitorService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(5, options.Value.ProbeIntervalSeconds));
        using var timer = new PeriodicTimer(interval);
        while (!stoppingToken.IsCancellationRequested)
        {
            await ProbeAllAsync(stoppingToken);
            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task ProbeAllAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<DeviceRecord> paired;
        try
        {
            paired = (await store.GetDevicesAsync(cancellationToken)).Where(device => device.IsPaired).ToArray();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "读取设备列表失败，跳过本轮在线探测。");
            return;
        }

        await Parallel.ForEachAsync(
            paired,
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken },
            async (device, token) =>
            {
                try
                {
                    await devices.ProbeAsync(device, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    // Normal shutdown.
                }
                catch (Exception exception)
                {
                    logger.LogDebug(exception, "设备 {DeviceName} 在线探测失败。", device.Name);
                }
            });
    }
}
