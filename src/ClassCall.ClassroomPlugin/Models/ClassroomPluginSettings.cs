namespace ClassCall.ClassroomPlugin.Models;

public sealed class ClassroomPluginSettings
{
    public string DeviceId { get; set; } = Guid.NewGuid().ToString("N");

    public string DeviceName { get; set; } = Environment.MachineName;

    public int Port { get; set; } = 45871;

    public string PairingPin { get; set; } = string.Empty;

    public string CertificatePassword { get; set; } = string.Empty;

    public PairingSecurityState PairingSecurity { get; set; } = new();

    public string MaskText { get; set; } = "{severity}叫号提醒 · {sender}";

    public bool MaskTtsEnabled { get; set; } = true;

    public double MaskDurationSeconds { get; set; } = 4;

    public bool OverlayTtsEnabled { get; set; } = true;

    public double OverlayDurationSeconds { get; set; } = 15;

    public bool SoundEnabled { get; set; } = true;

    public string SoundPath { get; set; } = string.Empty;

    public List<PairedServerRecord> PairedServers { get; set; } = [];
}

public sealed class PairingSecurityState
{
    public DateTimeOffset WindowStartedUtc { get; set; } = DateTimeOffset.UtcNow;

    public int FailedAttempts { get; set; }

    public DateTimeOffset? LockedUntilUtc { get; set; }
}

public sealed class PairedServerRecord
{
    public required string ServerId { get; set; }

    public required string ServerName { get; set; }

    public required string TokenHash { get; set; }

    public DateTimeOffset PairedAtUtc { get; set; }

    public DateTimeOffset LastSeenUtc { get; set; }
}
