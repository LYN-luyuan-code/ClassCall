namespace ClassCall.Protocol.Dtos;

public sealed record PairRequestDto(
    string ServerId,
    string ServerName,
    string ClientNonce,
    string PinProof);

public sealed record PairResponseDto(
    bool Success,
    string? Token,
    string DeviceId,
    string DeviceName,
    string? ErrorCode = null,
    string? Message = null,
    DateTimeOffset? LockedUntilUtc = null);

public sealed record RevokeRequestDto(
    string ServerId,
    string Token);

public sealed record RevokeResponseDto(
    bool Success,
    string Message);
