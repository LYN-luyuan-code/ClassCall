using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ClassCall.ClassroomPlugin.Models;
using ClassCall.ClassroomPlugin.Notifications;
using ClassCall.ClassroomPlugin.Services;
using ClassCall.Protocol;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Helpers.UI;
using ClassIsland.Shared;

namespace ClassCall.ClassroomPlugin.Views;

[SettingsPageInfo(
    "classcall.classroom.settings",
    "ClassCall 教室端",
    "\uE02B",
    "\uE02A")]
public partial class ClassroomSettingsPage : SettingsPageBase
{
    private readonly ClassroomSettingsStore _settingsStore;
    private readonly ClassCallNotificationProvider _notificationProvider;
    private readonly ClassroomTcpServer _tcpServer;
    private bool _isRefreshing;

    public ClassroomSettingsPage() : this(
        IAppHost.GetService<ClassroomSettingsStore>(),
        IAppHost.GetService<ClassCallNotificationProvider>(),
        IAppHost.GetService<ClassroomTcpServer>())
    {
    }

    public ClassroomSettingsPage(
        ClassroomSettingsStore settingsStore,
        ClassCallNotificationProvider notificationProvider,
        ClassroomTcpServer tcpServer)
    {
        _settingsStore = settingsStore;
        _notificationProvider = notificationProvider;
        _tcpServer = tcpServer;
        InitializeComponent();
        _settingsStore.Changed += SettingsStoreOnChanged;
        _tcpServer.ListenerStatusChanged += TcpServerOnListenerStatusChanged;
        DetachedFromVisualTree += (_, _) =>
        {
            _settingsStore.Changed -= SettingsStoreOnChanged;
            _tcpServer.ListenerStatusChanged -= TcpServerOnListenerStatusChanged;
        };
        RefreshView();
    }

    private void SettingsStoreOnChanged(object? sender, EventArgs eventArgs) =>
        Dispatcher.UIThread.Post(RefreshView);

    private void TcpServerOnListenerStatusChanged(object? sender, EventArgs eventArgs) =>
        Dispatcher.UIThread.Post(() => ListenerStatusText.Text = _tcpServer.ListenerStatusMessage);

    private void RefreshView()
    {
        if (_isRefreshing)
        {
            return;
        }

        _isRefreshing = true;
        try
        {
            var settings = _settingsStore.GetSnapshot();
            DeviceNameBox.Text = settings.DeviceName;
            PortBox.Value = settings.Port;
            IpAddressesText.Text = NetworkAddressProvider.GetLocalAddresses() is { Length: > 0 } addresses
                ? string.Join("  ·  ", addresses.Select(address => $"{address}:{settings.Port}"))
                : "暂未检测到可用局域网 IPv4 地址";
            PairingPinText.Text = string.Join("  ", settings.PairingPin.ToCharArray());
            DeviceIdText.Text = settings.DeviceId;
            ListenerStatusText.Text = _tcpServer.ListenerStatusMessage;
            MaskTextBox.Text = settings.MaskText;
            MaskDurationBox.Value = (decimal)settings.MaskDurationSeconds;
            MaskTtsCheckBox.IsChecked = settings.MaskTtsEnabled;
            OverlayDurationBox.Value = (decimal)settings.OverlayDurationSeconds;
            OverlayTtsCheckBox.IsChecked = settings.OverlayTtsEnabled;
            SoundEnabledCheckBox.IsChecked = settings.SoundEnabled;
            SoundPathBox.Text = settings.SoundPath;
            RefreshPairedServers(settings.PairedServers);
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    private void RefreshPairedServers(IReadOnlyCollection<PairedServerRecord> pairedServers)
    {
        PairedServersPanel.Children.Clear();
        if (pairedServers.Count == 0)
        {
            PairedServersPanel.Children.Add(new TextBlock
            {
                Text = "尚未配对办公室服务器。请在办公室端添加设备并输入上方四位配对码。",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Opacity = 0.66
            });
            return;
        }

        foreach (var paired in pairedServers.OrderBy(server => server.ServerName, StringComparer.CurrentCulture))
        {
            var revokeButton = new Button
            {
                Content = "撤销授权",
                VerticalAlignment = VerticalAlignment.Center,
                Tag = paired.ServerId
            };
            revokeButton.Click += RevokeServer_OnClick;
            var details = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = paired.ServerName, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                    new TextBlock
                    {
                        Text = $"ID：{paired.ServerId}  ·  最后连接：{paired.LastSeenUtc.ToLocalTime():yyyy-MM-dd HH:mm}",
                        Opacity = 0.62,
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap
                    }
                }
            };
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 12,
                Children = { details, revokeButton }
            };
            Grid.SetColumn(revokeButton, 1);
            PairedServersPanel.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10),
                Child = grid
            });
        }
    }

    private void SaveConnectionSettings_OnLostFocus(object? sender, RoutedEventArgs eventArgs)
    {
        if (_isRefreshing)
        {
            return;
        }

        _settingsStore.Update(settings =>
        {
            settings.DeviceName = DeviceNameBox.Text ?? string.Empty;
            settings.Port = (int)(PortBox.Value ?? settings.Port);
        });
    }

    private void SaveNotificationSettings_OnLostFocus(object? sender, RoutedEventArgs eventArgs) =>
        SaveNotificationSettings();

    private void NotificationToggle_OnClick(object? sender, RoutedEventArgs eventArgs) =>
        SaveNotificationSettings();

    private void SaveNotificationSettings()
    {
        if (_isRefreshing)
        {
            return;
        }

        _settingsStore.Update(settings =>
        {
            settings.MaskText = MaskTextBox.Text ?? string.Empty;
            settings.MaskDurationSeconds = (double)(MaskDurationBox.Value ?? (decimal)settings.MaskDurationSeconds);
            settings.MaskTtsEnabled = MaskTtsCheckBox.IsChecked == true;
            settings.OverlayDurationSeconds = (double)(OverlayDurationBox.Value ?? (decimal)settings.OverlayDurationSeconds);
            settings.OverlayTtsEnabled = OverlayTtsCheckBox.IsChecked == true;
            settings.SoundEnabled = SoundEnabledCheckBox.IsChecked == true;
            settings.SoundPath = SoundPathBox.Text ?? string.Empty;
        });
    }

    private async void RefreshPairingPin_OnClick(object? sender, RoutedEventArgs eventArgs)
    {
        var confirmed = await ContentDialogHelper.ShowConfirmationDialog(
            "刷新四位配对码？",
            "新配对码仍然永不过期。旧配对码会立即失效，但已配对办公室的授权不会受影响。",
            root: TopLevel.GetTopLevel(this),
            positiveText: "确认刷新",
            negativeText: "取消");
        if (!confirmed)
        {
            return;
        }

        _settingsStore.RotatePairingPin();
        PreviewStatusText.Text = "配对码已刷新";
    }

    private async void RevokeServer_OnClick(object? sender, RoutedEventArgs eventArgs)
    {
        if (sender is not Button { Tag: string serverId } button)
        {
            return;
        }

        var confirmed = await ContentDialogHelper.ShowConfirmationDialog(
            "撤销办公室授权？",
            $"撤销后，“{FindServerName(serverId)}”必须重新使用四位配对码才能发送叫号。",
            root: TopLevel.GetTopLevel(this),
            positiveText: "撤销授权",
            negativeText: "取消");
        if (!confirmed)
        {
            return;
        }

        button.IsEnabled = false;
        _settingsStore.RevokePairedServer(serverId);
    }

    private string FindServerName(string serverId) =>
        _settingsStore.GetSnapshot().PairedServers.FirstOrDefault(x => x.ServerId == serverId)?.ServerName
        ?? "该办公室服务器";

    private async void BrowseSound_OnClick(object? sender, RoutedEventArgs eventArgs)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is not { CanOpen: true } storageProvider)
        {
            PreviewStatusText.Text = "当前环境无法打开文件选择器";
            return;
        }

        var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择叫号提示音",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("音频文件")
                {
                    Patterns = ["*.wav", "*.mp3", "*.flac", "*.ogg", "*.m4a"]
                }
            ]
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        SoundPathBox.Text = path;
        SaveNotificationSettings();
    }

    private void Preview_OnClick(object? sender, RoutedEventArgs eventArgs)
    {
        SaveNotificationSettings();
        var ack = _notificationProvider.Preview();
        PreviewStatusText.Text = ack.State == AnnouncementStates.Accepted
            ? "预览已加入提醒队列"
            : ack.Message;
    }
}
