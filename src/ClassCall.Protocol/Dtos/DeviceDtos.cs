namespace ClassCall.Protocol.Dtos;

public sealed record DeviceHelloDto(
    string DeviceId,
    string DeviceName,
    int Port,
    string CertificateFingerprint,
    string ChallengeId,
    string ChallengeSalt,
    string ChallengeNonce,
    int Pbkdf2Iterations);

public sealed record HealthRequestDto(string ServerId, string Token);

public sealed record DeviceHealthDto(
    string DeviceId,
    string DeviceName,
    int Port,
    string[] IpAddresses,
    string PluginVersion,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset CheckedAtUtc,
    int QueueLength,
    bool IsAnnouncing);
