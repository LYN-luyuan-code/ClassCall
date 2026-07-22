using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClassCall.OfficeServer.Models;

public enum AnnouncementSeverity
{
    Normal,
    Important,
    Urgent,
    Immediate
}

public static class AnnouncementSeverityExtensions
{
    public static string ToWireValue(this AnnouncementSeverity value) => value switch
    {
        AnnouncementSeverity.Normal => "normal",
        AnnouncementSeverity.Important => "important",
        AnnouncementSeverity.Urgent => "urgent",
        AnnouncementSeverity.Immediate => "immediate",
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, null)
    };

    public static AnnouncementSeverity ParseWireValue(string value) => value.Trim().ToLowerInvariant() switch
    {
        "normal" => AnnouncementSeverity.Normal,
        "important" => AnnouncementSeverity.Important,
        "urgent" => AnnouncementSeverity.Urgent,
        "immediate" => AnnouncementSeverity.Immediate,
        _ => throw new ArgumentException("权重必须为 normal、important、urgent 或 immediate。", nameof(value))
    };
}

public sealed record DeviceRecord(
    string Id,
    string? RemoteDeviceId,
    string Name,
    string Host,
    int Port,
    string? CertificateFingerprint,
    string? ProtectedAccessToken,
    bool IsPaired,
    bool IsOnline,
    DateTimeOffset? LastSeenUtc,
    string? LastError,
    int SortOrder,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc);

public sealed record DevicePublicDto(
    string Id,
    string Name,
    string Host,
    int Port,
    bool IsPaired,
    bool IsOnline,
    DateTimeOffset? LastSeenUtc,
    string? LastError,
    int SortOrder,
    string? RemoteDeviceId);

public sealed record SenderRecord(
    string Id,
    string DisplayName,
    int SortOrder,
    bool IsEnabled,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc);

public sealed record TemplateRecord(
    string Id,
    string Name,
    string Pattern,
    string? Description,
    AnnouncementSeverity DefaultSeverity,
    IReadOnlyList<string> Variables,
    int SortOrder,
    bool IsEnabled,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc);

public sealed record AnnouncementRecord(
    string EventId,
    string? SenderId,
    string? SenderDisplayName,
    string BodyText,
    AnnouncementSeverity Severity,
    string? TemplateId,
    IReadOnlyDictionary<string, string> Variables,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    string BrowserSessionId,
    DateTimeOffset CreatedUtc);

public sealed record AnnouncementTargetRecord(
    string EventId,
    string DeviceId,
    string DeviceName,
    string Status,
    string? Message,
    DateTimeOffset UpdatedUtc,
    DateTimeOffset? AcceptedAtUtc,
    DateTimeOffset? MaskShownAtUtc,
    DateTimeOffset? OverlayShownAtUtc,
    DateTimeOffset? CompletedAtUtc);

public sealed record AnnouncementHistoryItem(
    AnnouncementRecord Announcement,
    IReadOnlyList<AnnouncementTargetRecord> Targets);

public sealed record RecoverableAnnouncement(
    AnnouncementRecord Announcement,
    IReadOnlyList<AnnouncementTargetRecord> Targets,
    IReadOnlyList<DeviceRecord> Devices);

public sealed record DevicePairingPersistenceResult(
    DeviceRecord Device,
    IReadOnlyList<string> RemovedDuplicateDeviceIds);

public sealed record AddDeviceRequest(string Name, string Host, int Port);
public sealed record UpdateDeviceRequest(string? Name, string? Host, int? Port, int? SortOrder);
public sealed record QuickPairDeviceRequest(string Host, int Port, string Pin, string? Name);
public sealed record PairDeviceRequest(string Pin);
public sealed record UpsertSenderRequest(string DisplayName, int SortOrder = 0, bool IsEnabled = true);
public sealed record UpsertTemplateRequest(
    string Name,
    string Pattern,
    string? Description,
    string? DefaultSeverity,
    IReadOnlyList<string>? Variables,
    int SortOrder = 0,
    bool IsEnabled = true);

public sealed record CreateAnnouncementRequest(
    [property: JsonPropertyName("targetDeviceIds")] IReadOnlyList<string>? DeviceIds,
    string? SenderId,
    string? SenderDisplayName,
    string BodyText,
    string Severity,
    string? TemplateId,
    IReadOnlyDictionary<string, string>? Variables,
    string? EventId,
    DateTimeOffset? ExpiresAtUtc,
    int? ExpiresInSeconds);

public sealed record AnnouncementAcceptedResponse(
    string EventId,
    string Status,
    string Message,
    IReadOnlyList<AnnouncementTargetRecord> Targets);

public sealed record SetSessionRequest(string? SenderId);

public sealed record BootstrapResponse(
    bool IsLocalAdmin,
    object ServerInfo,
    object Session,
    IReadOnlyList<SenderRecord> Senders,
    IReadOnlyList<DevicePublicDto> Devices,
    IReadOnlyList<TemplateRecord> Templates);

public sealed record ApiError(string Code, string Message, object? Details = null);

public sealed record ServerEvent(string Type, DateTimeOffset TimestampUtc, object Data);

internal static class ModelJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
}
