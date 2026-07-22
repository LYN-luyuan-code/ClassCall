using System.Text.Json;
using ClassCall.ClassroomPlugin.Models;
using ClassCall.Protocol.Security;
using Microsoft.Extensions.Logging;

namespace ClassCall.ClassroomPlugin.Services;

public sealed class ClassroomSettingsStore
{
    private readonly object _gate = new();
    private readonly ILogger<ClassroomSettingsStore> _logger;
    private readonly string _settingsPath;
    private ClassroomPluginSettings _settings;

    public ClassroomSettingsStore(string pluginConfigFolder, ILogger<ClassroomSettingsStore> logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginConfigFolder);
        _logger = logger;
        DataDirectory = Path.GetFullPath(pluginConfigFolder);
        Directory.CreateDirectory(DataDirectory);
        _settingsPath = Path.Combine(DataDirectory, "settings.json");
        CertificatePath = Path.Combine(DataDirectory, "classcall-device.pfx");
        _settings = Load();
        Normalize(_settings);
        SaveLocked();
    }

    public string DataDirectory { get; }

    public string CertificatePath { get; }

    public event EventHandler? Changed;

    public ClassroomPluginSettings GetSnapshot()
    {
        lock (_gate)
        {
            return Clone(_settings);
        }
    }

    public void Update(Action<ClassroomPluginSettings> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        lock (_gate)
        {
            update(_settings);
            Normalize(_settings);
            SaveLocked();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public string RotatePairingPin()
    {
        var nextPin = PairingProof.GeneratePin();
        Update(settings =>
        {
            settings.PairingPin = nextPin;
            settings.PairingSecurity = new PairingSecurityState();
        });
        return nextPin;
    }

    public bool TryUpsertPairedServer(
        string expectedPairingPin,
        string serverId,
        string serverName,
        string tokenHash)
    {
        lock (_gate)
        {
            if (!string.Equals(_settings.PairingPin, expectedPairingPin, StringComparison.Ordinal))
            {
                return false;
            }

            var existing = _settings.PairedServers.FirstOrDefault(x => x.ServerId == serverId);
            if (existing is null)
            {
                _settings.PairedServers.Add(new PairedServerRecord
                {
                    ServerId = serverId,
                    ServerName = serverName,
                    TokenHash = tokenHash,
                    PairedAtUtc = DateTimeOffset.UtcNow,
                    LastSeenUtc = DateTimeOffset.UtcNow
                });
            }
            else
            {
                existing.ServerName = serverName;
                existing.TokenHash = tokenHash;
                existing.PairedAtUtc = DateTimeOffset.UtcNow;
                existing.LastSeenUtc = DateTimeOffset.UtcNow;
            }

            SaveLocked();
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool RevokePairedServer(string serverId)
    {
        var removed = false;
        Update(settings =>
            removed = settings.PairedServers.RemoveAll(x => x.ServerId == serverId) > 0);
        return removed;
    }

    public bool TryAuthenticate(string serverId, string token)
    {
        PairedServerRecord? paired;
        var changed = false;
        lock (_gate)
        {
            paired = _settings.PairedServers.FirstOrDefault(x => x.ServerId == serverId);
            if (paired is null || !PairingProof.VerifyToken(token, paired.TokenHash))
            {
                return false;
            }

            if (DateTimeOffset.UtcNow - paired.LastSeenUtc > TimeSpan.FromMinutes(1))
            {
                paired.LastSeenUtc = DateTimeOffset.UtcNow;
                SaveLocked();
                changed = true;
            }
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return true;
    }

    private ClassroomPluginSettings Load()
    {
        if (!File.Exists(_settingsPath))
        {
            return new ClassroomPluginSettings();
        }

        try
        {
            return JsonSerializer.Deserialize<ClassroomPluginSettings>(
                       File.ReadAllText(_settingsPath), JsonOptions())
                   ?? new ClassroomPluginSettings();
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            var backupPath = $"{_settingsPath}.invalid-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}";
            try
            {
                File.Copy(_settingsPath, backupPath, true);
            }
            catch (Exception backupException) when (backupException is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(backupException, "备份损坏的 ClassCall 设置失败。 ");
            }

            _logger.LogError(exception, "读取 ClassCall 设置失败，已恢复安全默认值。 ");
            return new ClassroomPluginSettings();
        }
    }

    private void SaveLocked()
    {
        var temporaryPath = $"{_settingsPath}.tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(_settings, JsonOptions()));
        File.Move(temporaryPath, _settingsPath, true);
    }

    private static void Normalize(ClassroomPluginSettings settings)
    {
        if (!Guid.TryParse(settings.DeviceId, out _))
        {
            settings.DeviceId = Guid.NewGuid().ToString("N");
        }

        settings.DeviceName = string.IsNullOrWhiteSpace(settings.DeviceName)
            ? Environment.MachineName
            : settings.DeviceName.Trim()[..Math.Min(settings.DeviceName.Trim().Length, 80)];
        settings.Port = Math.Clamp(settings.Port, 1024, 65535);
        if (!PairingProof.IsValidPin(settings.PairingPin))
        {
            settings.PairingPin = PairingProof.GeneratePin();
        }

        if (string.IsNullOrWhiteSpace(settings.CertificatePassword))
        {
            settings.CertificatePassword = PairingProof.GenerateNonce(32);
        }

        settings.PairingSecurity ??= new PairingSecurityState();
        settings.PairingSecurity.FailedAttempts = Math.Clamp(settings.PairingSecurity.FailedAttempts, 0, 5);
        if (settings.PairingSecurity.WindowStartedUtc == default ||
            settings.PairingSecurity.WindowStartedUtc > DateTimeOffset.UtcNow.AddMinutes(5))
        {
            settings.PairingSecurity.WindowStartedUtc = DateTimeOffset.UtcNow;
        }

        if (settings.PairingSecurity.LockedUntilUtc is { } lockedUntil &&
            (lockedUntil <= DateTimeOffset.UtcNow || lockedUntil > DateTimeOffset.UtcNow.AddHours(1)))
        {
            settings.PairingSecurity.LockedUntilUtc = null;
            if (lockedUntil > DateTimeOffset.UtcNow.AddHours(1))
            {
                settings.PairingSecurity.FailedAttempts = 0;
            }
        }

        settings.MaskText = string.IsNullOrWhiteSpace(settings.MaskText)
            ? "{severity}叫号提醒 · {sender}"
            : settings.MaskText.Trim()[..Math.Min(settings.MaskText.Trim().Length, 200)];
        settings.MaskDurationSeconds = Math.Clamp(settings.MaskDurationSeconds, 1, 30);
        settings.OverlayDurationSeconds = Math.Clamp(settings.OverlayDurationSeconds, 1, 120);
        settings.SoundPath = settings.SoundPath?.Trim() ?? string.Empty;
        if (settings.SoundPath.Length > 1024)
        {
            settings.SoundPath = settings.SoundPath[..1024];
        }
        settings.PairedServers ??= [];
        settings.PairedServers = settings.PairedServers
            .Where(x => !string.IsNullOrWhiteSpace(x.ServerId) &&
                        x.TokenHash is { Length: 64 } &&
                        x.TokenHash.All(Uri.IsHexDigit))
            .GroupBy(x => x.ServerId, StringComparer.Ordinal)
            .Select(x => x.Last())
            .ToList();
    }

    private static ClassroomPluginSettings Clone(ClassroomPluginSettings value) =>
        JsonSerializer.Deserialize<ClassroomPluginSettings>(
            JsonSerializer.Serialize(value, JsonOptions()), JsonOptions())!;

    private static JsonSerializerOptions JsonOptions() => new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };
}
