using ClassCall.ClassroomPlugin.Notifications;
using ClassCall.ClassroomPlugin.Services;
using ClassCall.ClassroomPlugin.Views;
using ClassIsland.Core.Abstractions;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Extensions.Registry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ClassCall.ClassroomPlugin;

[PluginEntrance]
public sealed class Plugin : PluginBase
{
    public override void Initialize(HostBuilderContext context, IServiceCollection services)
    {
        var configFolder = PluginConfigFolder;
        services.AddSingleton(sp => new ClassroomSettingsStore(
            configFolder,
            sp.GetRequiredService<ILogger<ClassroomSettingsStore>>()));
        services.AddSingleton<DeviceCertificateService>();
        services.AddSingleton<PairingAttemptLimiter>();
        services.AddSingleton<ClassroomInboxStore>();

        // AddNotificationProvider 会登记官方提醒提供方，同时默认添加一个 hosted-service 描述符。
        // 将该描述符替换为指向同一单例的工厂，避免 TCP 服务与设置页拿到第二个 provider 实例。
        services.AddNotificationProvider<ClassCallNotificationProvider>();
        var automaticHostedDescriptor = services.LastOrDefault(descriptor =>
            descriptor.ServiceType == typeof(IHostedService) &&
            descriptor.ImplementationType == typeof(ClassCallNotificationProvider));
        if (automaticHostedDescriptor is null)
        {
            throw new InvalidOperationException("无法定位 ClassCall 提醒提供方的 hosted-service 注册。 ");
        }

        services.Remove(automaticHostedDescriptor);
        services.AddSingleton<ClassCallNotificationProvider>();
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<ClassCallNotificationProvider>());

        services.AddSingleton<ClassroomTcpServer>();
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<ClassroomTcpServer>());
        services.AddSettingsPage<ClassroomSettingsPage>();
    }
}
