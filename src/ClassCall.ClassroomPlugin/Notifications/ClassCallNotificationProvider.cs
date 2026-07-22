using Avalonia.Media;
using Avalonia.Threading;
using System.Text.Json;
using ClassCall.ClassroomPlugin.Services;
using ClassCall.Protocol;
using ClassCall.Protocol.Dtos;
using ClassIsland.Core.Abstractions.Services.NotificationProviders;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Models.Notification;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ClassCall.ClassroomPlugin.Notifications;

[NotificationProviderInfo(
    "d2d9910b-d894-48b7-9d9e-e21cc806b445",
    "ClassCall 叫号",
    "\uE02B",
    "显示由办公室 ClassCall 服务器发送的叫号。")]
public sealed class ClassCallNotificationProvider : NotificationProviderBase, IHostedService
{
    private readonly object _gate = new();
    private readonly PriorityQueue<QueuedAnnouncement, QueuePriority> _queue = new();
    private readonly SemaphoreSlim _queueSignal = new(0);
    private readonly Dictionary<string, QueuedAnnouncement> _pendingActivation = new(StringComparer.Ordinal);
    private readonly ClassroomSettingsStore _settingsStore;
    private readonly ClassroomInboxStore _inboxStore;
    private readonly ILogger<ClassCallNotificationProvider> _logger;
    private CancellationTokenSource? _stoppingSource;
    private Task? _workerTask;
    private long _sequence;
    private CurrentPlayback? _current;

    public ClassCallNotificationProvider(
        ClassroomSettingsStore settingsStore,
        ClassroomInboxStore inboxStore,
        ILogger<ClassCallNotificationProvider> logger)
    {
        _settingsStore = settingsStore;
        _inboxStore = inboxStore;
        _logger = logger;
        IReadOnlyList<RestoredAnnouncement> restoredAnnouncements;
        try
        {
            restoredAnnouncements = _inboxStore.PrepareForStartup();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogError(exception,
                "ClassCall 无法整理持久 inbox；为避免重复提醒，本次启动不会恢复旧队列。");
            restoredAnnouncements = [];
        }

        foreach (var restored in restoredAnnouncements)
        {
            var queued = new QueuedAnnouncement(restored.ServerId, restored.Request);
            _queue.Enqueue(queued, new QueuePriority(-(int)restored.Request.Severity, ++_sequence));
            _queueSignal.Release();
        }
    }

    public event EventHandler<AnnouncementStatusChangedEventArgs>? StatusChanged;

    public int QueueLength
    {
        get
        {
            lock (_gate)
            {
                return _queue.Count + _pendingActivation.Count;
            }
        }
    }

    public bool IsAnnouncing
    {
        get
        {
            lock (_gate)
            {
                return _current is not null;
            }
        }
    }

    Task IHostedService.StartAsync(CancellationToken cancellationToken)
    {
        _stoppingSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _workerTask = RunQueueAsync(_stoppingSource.Token);
        return Task.CompletedTask;
    }

    async Task IHostedService.StopAsync(CancellationToken cancellationToken)
    {
        if (_stoppingSource is null)
        {
            return;
        }

        await _stoppingSource.CancelAsync();
        NotificationRequest? currentRequest;
        lock (_gate)
        {
            currentRequest = _current?.Request;
            if (_current is not null)
            {
                _current.Interrupted = true;
            }
        }

        if (currentRequest is not null)
        {
            Dispatcher.UIThread.Post(currentRequest.Cancel);
        }

        if (_workerTask is not null)
        {
            try
            {
                await _workerTask.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // ClassIsland 正在关闭。
            }
        }

        _stoppingSource.Dispose();
        _stoppingSource = null;
    }

    public AnnouncementAckDto Enqueue(
        string serverId,
        AnnouncementRequestDto request,
        bool activateImmediately = true)
    {
        var validationError = Validate(request);
        if (validationError is not null)
        {
            return Ack(request.EventId, AnnouncementStates.Invalid, validationError);
        }

        if (request.ExpiresAtUtc is { } expiresAt && expiresAt <= DateTimeOffset.UtcNow)
        {
            return Ack(request.EventId, AnnouncementStates.Expired, "该叫号已过期，未加入队列。 ");
        }

        InboxAcceptResult acceptResult;
        try
        {
            // 持久化成功后才能对办公室返回 accepted。
            acceptResult = _inboxStore.TryAccept(serverId, request);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogError(exception, "持久化 ClassCall 事件 {EventId} 失败。", request.EventId);
            return Ack(request.EventId, AnnouncementStates.Failed, "教室端无法安全保存该叫号，请稍后重试。 ");
        }

        if (acceptResult == InboxAcceptResult.Duplicate)
        {
            return Ack(request.EventId, AnnouncementStates.Duplicate, "该事件已接收，不会重复播放。 ");
        }

        if (acceptResult == InboxAcceptResult.Full)
        {
            return Ack(request.EventId, AnnouncementStates.Failed, "教室端待处理队列已满，请稍后重试。 ");
        }

        var queued = new QueuedAnnouncement(serverId, request with { Token = string.Empty });
        lock (_gate)
        {
            _pendingActivation[GetEventKey(serverId, request.EventId)] = queued;
        }

        if (activateImmediately)
        {
            Activate(serverId, request.EventId);
        }

        return Ack(request.EventId, AnnouncementStates.Accepted, "叫号已进入教室端队列。 ");
    }

    /// <summary>
    /// 将已经持久化的事件真正放进播放队列。TCP 服务会先完整写出 accepted ACK，
    /// 再调用本方法，避免 maskShown 等状态在 ACK 前抵达同一连接。
    /// </summary>
    public bool Activate(string serverId, string eventId)
    {
        NotificationRequest? requestToInterrupt = null;
        lock (_gate)
        {
            if (!_pendingActivation.Remove(GetEventKey(serverId, eventId), out var queued))
            {
                return false;
            }

            _queue.Enqueue(queued, new QueuePriority(-(int)queued.Request.Severity, ++_sequence));
            if (queued.Request.Severity == CallSeverity.Immediate &&
                _current is { Item.Request.Severity: not CallSeverity.Immediate } current)
            {
                current.Interrupted = true;
                requestToInterrupt = current.Request;
            }
        }

        _queueSignal.Release();
        if (requestToInterrupt is not null)
        {
            Dispatcher.UIThread.Post(requestToInterrupt.Cancel);
        }

        return true;
    }

    public AnnouncementAckDto Preview()
    {
        var request = new AnnouncementRequestDto(
            "preview",
            string.Empty,
            $"preview-{Guid.NewGuid():N}",
            "这是 ClassCall 叫号正文预览。",
            "预览老师",
            CallSeverity.Important,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow.AddMinutes(2));
        return Enqueue("preview", request);
    }

    private async Task RunQueueAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await _queueSignal.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            QueuedAnnouncement? queued = null;
            lock (_gate)
            {
                if (_queue.TryDequeue(out var item, out _))
                {
                    queued = item;
                }
            }

            if (queued is null)
            {
                continue;
            }

            if (queued.Request.ExpiresAtUtc is { } expiresAt && expiresAt <= DateTimeOffset.UtcNow)
            {
                RaiseStatus(queued.ServerId, queued.Request.EventId, AnnouncementStates.Expired,
                    "叫号在等待期间过期。 ");
                continue;
            }

            try
            {
                await PlayAsync(queued, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                RaiseStatus(queued.ServerId, queued.Request.EventId, AnnouncementStates.Interrupted,
                    "ClassIsland 正在关闭。 ");
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "播放 ClassCall 叫号 {EventId} 失败。 ", queued.Request.EventId);
                RaiseStatus(queued.ServerId, queued.Request.EventId, AnnouncementStates.Failed,
                    "教室端无法显示该叫号。 ");
            }
        }
    }

    private async Task PlayAsync(QueuedAnnouncement queued, CancellationToken cancellationToken)
    {
        var settings = _settingsStore.GetSnapshot();
        var soundPath = settings.SoundPath;
        if (!string.IsNullOrWhiteSpace(soundPath) && !File.Exists(soundPath))
        {
            _logger.LogWarning(
                "ClassCall 自定义提示音不存在：{SoundPath}。本次提醒将回退到 ClassIsland 默认提示音。",
                soundPath);
            soundPath = string.Empty;
        }

        var color = new SolidColorBrush(GetSeverityColor(queued.Request.Severity));
        var maskText = BuildMaskText(settings.DeviceName, settings.MaskText, queued.Request);
        var maskContent = NotificationContent.CreateTwoIconsMask(
            maskText,
            leftIcon: "lucide(\ue0ff)",
            rightIcon: GetSeverityIcon(queued.Request.Severity),
            hasRightIcon: true,
            factory: content =>
            {
                content.Duration = TimeSpan.FromSeconds(settings.MaskDurationSeconds);
                content.IsSpeechEnabled = settings.MaskTtsEnabled;
                content.SpeechContent = maskText;
                content.Color = color;
            });
        var overlayContent = NotificationContent.CreateSimpleTextContent(
            queued.Request.Body.Trim(),
            content =>
            {
                content.Duration = TimeSpan.FromSeconds(settings.OverlayDurationSeconds);
                content.IsSpeechEnabled = settings.OverlayTtsEnabled;
                content.SpeechContent = queued.Request.Body.Trim();
                content.Color = color;
            });
        var notification = new NotificationRequest
        {
            MaskContent = maskContent,
            OverlayContent = overlayContent,
            RequestNotificationSettings =
            {
                IsSettingsEnabled = true,
                IsSpeechEnabled = settings.MaskTtsEnabled || settings.OverlayTtsEnabled,
                IsNotificationEffectEnabled = true,
                IsNotificationSoundEnabled = settings.SoundEnabled,
                NotificationSoundPath = soundPath,
                IsNotificationTopmostEnabled = true
            }
        };

        var completed = new TaskCompletionSource<PlaybackResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        notification.Completed += (_, _) => completed.TrySetResult(PlaybackResult.Completed);
        notification.Canceled += (_, _) => completed.TrySetResult(PlaybackResult.Interrupted);
        var playback = new CurrentPlayback(queued, notification);
        lock (_gate)
        {
            _current = playback;
        }

        using var observerSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var observer = ObserveSessionsAsync(playback, observerSource.Token);
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => ShowNotification(notification));
            var result = await completed.Task.WaitAsync(cancellationToken);
            if (result == PlaybackResult.Completed)
            {
                if (notification.MaskSession.SessionStartTime == DateTime.MinValue)
                {
                    RaiseStatus(queued.ServerId, queued.Request.EventId, AnnouncementStates.Failed,
                        "ClassIsland 提醒当前被禁用，叫号未显示。 ");
                }
                else
                {
                    RaiseStatus(queued.ServerId, queued.Request.EventId, AnnouncementStates.Completed);
                }
            }
            else
            {
                RaiseStatus(queued.ServerId, queued.Request.EventId, AnnouncementStates.Interrupted,
                    playback.Interrupted ? "已被立即执行叫号打断。 " : "叫号已被取消。 ");
            }
        }
        finally
        {
            await observerSource.CancelAsync();
            try
            {
                await observer;
            }
            catch (OperationCanceledException)
            {
                // 正常停止会话监视。
            }

            lock (_gate)
            {
                if (ReferenceEquals(_current, playback))
                {
                    _current = null;
                }
            }
        }
    }

    private async Task ObserveSessionsAsync(CurrentPlayback playback, CancellationToken cancellationToken)
    {
        var maskReported = false;
        var overlayReported = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            if (!maskReported && playback.Request.MaskSession.SessionStartTime != DateTime.MinValue)
            {
                maskReported = true;
                RaiseStatus(playback.Item.ServerId, playback.Item.Request.EventId, AnnouncementStates.MaskShown);
            }

            if (!overlayReported && playback.Request.OverlaySession.SessionStartTime != DateTime.MinValue)
            {
                overlayReported = true;
                RaiseStatus(playback.Item.ServerId, playback.Item.Request.EventId, AnnouncementStates.OverlayShown);
            }

            await Task.Delay(50, cancellationToken);
        }
    }

    private void RaiseStatus(string serverId, string eventId, string state, string? message = null)
    {
        var occurredAtUtc = DateTimeOffset.UtcNow;
        try
        {
            if (!_inboxStore.UpdateState(serverId, eventId, state, occurredAtUtc, message))
            {
                return;
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogError(exception, "持久化 ClassCall 事件 {EventId} 的 {State} 状态失败。", eventId, state);
            return;
        }

        StatusChanged?.Invoke(this, new AnnouncementStatusChangedEventArgs(
            serverId,
            new AnnouncementEventStatusDto(eventId, state, occurredAtUtc, message)));
    }

    private static AnnouncementAckDto Ack(string eventId, string state, string? message = null) =>
        new(eventId ?? string.Empty, state, DateTimeOffset.UtcNow, message);

    private static string? Validate(AnnouncementRequestDto request)
    {
        if (string.IsNullOrWhiteSpace(request.EventId) || request.EventId.Length > 128)
        {
            return "eventId 不能为空且不能超过 128 个字符。 ";
        }

        if (string.IsNullOrWhiteSpace(request.Body) || request.Body.Length > 2000)
        {
            return "叫号正文不能为空且不能超过 2000 个字符。 ";
        }

        if (request.SenderName?.Length > 100)
        {
            return "发送身份不能超过 100 个字符。 ";
        }

        if (request.MaskTextOverride?.Length > 200)
        {
            return "遮罩文字不能超过 200 个字符。 ";
        }

        if (!Enum.IsDefined(request.Severity))
        {
            return "叫号权重无效。 ";
        }

        return null;
    }

    private static string GetEventKey(string serverId, string eventId) => $"{serverId}\n{eventId}";

    private static string BuildMaskText(
        string deviceName,
        string localTemplate,
        AnnouncementRequestDto request)
    {
        var severity = GetSeverityLabel(request.Severity);
        var source = string.IsNullOrWhiteSpace(request.MaskTextOverride)
            ? localTemplate
            : request.MaskTextOverride.Trim();
        var text = source
            .Replace("{severity}", severity, StringComparison.OrdinalIgnoreCase)
            .Replace("{sender}", request.SenderName ?? "无身份", StringComparison.OrdinalIgnoreCase)
            .Replace("{device}", deviceName, StringComparison.OrdinalIgnoreCase)
            .Trim();
        return text.Contains(severity, StringComparison.Ordinal)
            ? text
            : $"【{severity}】{text}";
    }

    public static string GetSeverityLabel(CallSeverity severity) => severity switch
    {
        CallSeverity.Normal => "一般",
        CallSeverity.Important => "重要",
        CallSeverity.Urgent => "紧急",
        CallSeverity.Immediate => "立即执行",
        _ => "未知"
    };

    private static Color GetSeverityColor(CallSeverity severity) => severity switch
    {
        CallSeverity.Normal => Color.Parse("#22C55E"),
        CallSeverity.Important => Color.Parse("#3B82F6"),
        CallSeverity.Urgent => Color.Parse("#F59E0B"),
        CallSeverity.Immediate => Color.Parse("#EF4444"),
        _ => Color.Parse("#64748B")
    };

    private static string GetSeverityIcon(CallSeverity severity) => severity switch
    {
        CallSeverity.Normal => "lucide(\ue061)",
        CallSeverity.Important => "lucide(\ue04f)",
        CallSeverity.Urgent => "lucide(\ue002)",
        CallSeverity.Immediate => "lucide(\ue1e9)",
        _ => "lucide(\ue0ff)"
    };

    private sealed record QueuedAnnouncement(string ServerId, AnnouncementRequestDto Request);

    private sealed class CurrentPlayback(QueuedAnnouncement item, NotificationRequest request)
    {
        public QueuedAnnouncement Item { get; } = item;

        public NotificationRequest Request { get; } = request;

        public bool Interrupted { get; set; }
    }

    private readonly record struct QueuePriority(int SeverityOrder, long Sequence) : IComparable<QueuePriority>
    {
        public int CompareTo(QueuePriority other)
        {
            var severity = SeverityOrder.CompareTo(other.SeverityOrder);
            return severity != 0 ? severity : Sequence.CompareTo(other.Sequence);
        }
    }

    private enum PlaybackResult
    {
        Completed,
        Interrupted
    }
}

public sealed class AnnouncementStatusChangedEventArgs(
    string serverId,
    AnnouncementEventStatusDto status) : EventArgs
{
    public string ServerId { get; } = serverId;

    public AnnouncementEventStatusDto Status { get; } = status;
}
