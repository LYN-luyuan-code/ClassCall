namespace ClassCall.Protocol.Dtos;

public sealed record AnnouncementRequestDto(
    string ServerId,
    string Token,
    string EventId,
    string Body,
    string? SenderName,
    CallSeverity Severity,
    DateTimeOffset SentAtUtc,
    DateTimeOffset? ExpiresAtUtc = null,
    string? MaskTextOverride = null);

public sealed record AnnouncementAckDto(
    string EventId,
    string State,
    DateTimeOffset OccurredAtUtc,
    string? Message = null);

public sealed record AnnouncementEventStatusDto(
    string EventId,
    string State,
    DateTimeOffset OccurredAtUtc,
    string? Message = null);
