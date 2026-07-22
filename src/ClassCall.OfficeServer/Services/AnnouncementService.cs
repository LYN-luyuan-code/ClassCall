using System.Text.RegularExpressions;
using ClassCall.OfficeServer.Data;
using ClassCall.OfficeServer.Events;
using ClassCall.OfficeServer.Models;
using ClassCall.OfficeServer.Options;
using Microsoft.Extensions.Options;

namespace ClassCall.OfficeServer.Services;

public sealed partial class AnnouncementService(
    OfficeStore store,
    AnnouncementDispatchQueue queue,
    ServerEventHub eventHub,
    IOptions<OfficeServerOptions> options)
{
    public async Task<AnnouncementAcceptedResponse> CreateAsync(
        CreateAnnouncementRequest request,
        string browserSessionId,
        CancellationToken cancellationToken = default)
    {
        var body = request.BodyText?.Trim() ?? string.Empty;
        if (body.Length is 0 || body.Length > options.Value.MaxAnnouncementLength)
        {
            throw new AnnouncementValidationException(
                $"正文长度必须为 1 到 {options.Value.MaxAnnouncementLength} 个字符。", "invalidBody");
        }

        var requestedIds = request.DeviceIds?.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToArray() ?? [];
        if (requestedIds.Length == 0)
        {
                throw new AnnouncementValidationException("至少选择一个教室设备。", "noTargets");
        }
        if (requestedIds.Length > 256 || requestedIds.Any(id => id.Length > 128))
        {
            throw new AnnouncementValidationException("单次最多选择 256 个有效设备。", "tooManyTargets");
        }

        AnnouncementSeverity severity;
        try
        {
            if (string.IsNullOrWhiteSpace(request.Severity))
            {
                throw new ArgumentException("权重为空。");
            }
            severity = AnnouncementSeverityExtensions.ParseWireValue(request.Severity);
        }
        catch (ArgumentException)
        {
            throw new AnnouncementValidationException("权重必须为 normal、important、urgent 或 immediate。", "invalidSeverity");
        }

        var allDevices = await store.GetDevicesAsync(cancellationToken);
        var devicesById = allDevices.ToDictionary(device => device.Id, StringComparer.Ordinal);
        var missing = requestedIds.Where(id => !devicesById.ContainsKey(id)).ToArray();
        if (missing.Length > 0)
        {
            throw new AnnouncementValidationException("部分目标设备不存在。", "unknownTargets", missing);
        }
        var devices = requestedIds.Select(id => devicesById[id]).ToArray();
        var unpaired = devices.Where(device => !device.IsPaired).Select(device => device.Name).ToArray();
        if (unpaired.Length > 0)
        {
            throw new AnnouncementValidationException("部分目标设备尚未配对。", "unpairedTargets", unpaired);
        }

        string? senderId = null;
        string? senderName = string.IsNullOrWhiteSpace(request.SenderDisplayName) ? null : request.SenderDisplayName.Trim();
        if (senderName is { Length: > 80 } || senderName?.Any(char.IsControl) == true)
        {
            throw new AnnouncementValidationException("客观叫号的发送人名称最长 80 个字符且不能包含控制字符。", "invalidSenderName");
        }
        if (!string.IsNullOrWhiteSpace(request.SenderId))
        {
            var sender = await store.GetSenderAsync(request.SenderId, cancellationToken);
            if (sender is null || !sender.IsEnabled)
            {
                throw new AnnouncementValidationException("选择的发送身份不存在或已停用。", "invalidSender");
            }
            senderId = sender.Id;
            senderName = sender.DisplayName;
        }

        if (!string.IsNullOrWhiteSpace(request.TemplateId) &&
            await store.GetTemplateAsync(request.TemplateId, cancellationToken) is null)
        {
            throw new AnnouncementValidationException("选择的模板不存在。", "invalidTemplate");
        }

        var variables = ValidateVariables(request.Variables);

        var now = DateTimeOffset.UtcNow;
        var expires = request.ExpiresAtUtc ?? now.AddSeconds(
            Math.Clamp(request.ExpiresInSeconds ?? options.Value.DefaultExpirySeconds, 10, 86_400));
        if (expires <= now)
        {
            throw new AnnouncementValidationException("事件过期时间必须晚于当前时间。", "alreadyExpired");
        }

        var eventId = string.IsNullOrWhiteSpace(request.EventId)
            ? Guid.NewGuid().ToString("N")
            : request.EventId.Trim();
        if (!EventIdRegex().IsMatch(eventId))
        {
            throw new AnnouncementValidationException("事件编号格式无效。", "invalidEventId");
        }

        var announcement = new AnnouncementRecord(
            eventId,
            senderId,
            senderName,
            body,
            severity,
            request.TemplateId,
            variables,
            now,
            expires,
            browserSessionId,
            now);
        var created = await store.CreateAnnouncementAsync(announcement, devices, cancellationToken);
        if (!created)
        {
            var existing = await store.GetAnnouncementAsync(eventId, cancellationToken)
                ?? throw new InvalidOperationException("检测到重复事件，但无法读取原事件。");
            return new AnnouncementAcceptedResponse(
                eventId,
                "duplicate",
                "相同事件编号已存在，未重复发送。",
                existing.Targets);
        }

        // From this point onward the durable database transaction has committed. A browser
        // disconnect must not cancel the enqueue and leave a "ghost pending" announcement.
        await queue.EnqueueAsync(new QueuedAnnouncement(announcement, devices), CancellationToken.None);
        var queued = (await store.GetAnnouncementAsync(eventId, CancellationToken.None))!;
        eventHub.Publish("announcementQueued", queued);
        return new AnnouncementAcceptedResponse(eventId, "queued", "叫号已进入投递队列。", queued.Targets);
    }

    [GeneratedRegex("^[A-Za-z0-9._:-]{8,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex EventIdRegex();

    private static IReadOnlyDictionary<string, string> ValidateVariables(
        IReadOnlyDictionary<string, string>? supplied)
    {
        if (supplied is null || supplied.Count == 0)
        {
            return new Dictionary<string, string>();
        }
        if (supplied.Count > 32)
        {
            throw new AnnouncementValidationException("模板变量最多 32 个。", "tooManyVariables");
        }

        var result = new Dictionary<string, string>(supplied.Count, StringComparer.Ordinal);
        var totalLength = 0;
        foreach (var (rawKey, rawValue) in supplied)
        {
            var key = rawKey?.Trim() ?? string.Empty;
            var value = rawValue ?? string.Empty;
            if (key.Length is 0 or > 80 || key.Any(char.IsControl))
            {
                throw new AnnouncementValidationException("变量名长度必须为 1 到 80 个字符且不能包含控制字符。", "invalidVariableName");
            }
            if (value.Length > 500 || value.Any(character => char.IsControl(character) && character is not '\r' and not '\n' and not '\t'))
            {
                throw new AnnouncementValidationException("单个变量值最长 500 个字符。", "invalidVariableValue");
            }
            totalLength += key.Length + value.Length;
            if (totalLength > 4_000)
            {
                throw new AnnouncementValidationException("变量内容合计不能超过 4000 个字符。", "variablesTooLarge");
            }
            if (!result.TryAdd(key, value))
            {
                throw new AnnouncementValidationException("变量名不能重复。", "duplicateVariable");
            }
        }
        return result;
    }
}

public sealed class AnnouncementValidationException(
    string message,
    string code,
    object? details = null) : Exception(message)
{
    public string Code { get; } = code;
    public object? Details { get; } = details;
}
