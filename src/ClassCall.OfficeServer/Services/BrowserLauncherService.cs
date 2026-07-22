using System.Diagnostics;
using ClassCall.OfficeServer.Options;
using Microsoft.Extensions.Options;

namespace ClassCall.OfficeServer.Services;

public sealed class BrowserLauncherService(
    IHostApplicationLifetime lifetime,
    IOptions<OfficeServerOptions> options,
    ILogger<BrowserLauncherService> logger,
    IConfiguration configuration) : IHostedService
{
    private CancellationTokenRegistration _registration;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (configuration.GetValue<bool>("NoBrowser"))
        {
            logger.LogInformation("已通过 --no-browser 禁止自动打开浏览器。");
            return Task.CompletedTask;
        }
        _registration = lifetime.ApplicationStarted.Register(() =>
        {
            var url = $"http://127.0.0.1:{options.Value.Port}";
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                logger.LogInformation("已打开办公室 WebUI: {Url}", url);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "无法自动打开浏览器，请手动访问 {Url}", url);
            }
        });
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _registration.Dispose();
        return Task.CompletedTask;
    }
}
