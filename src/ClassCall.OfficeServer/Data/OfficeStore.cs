using System.Globalization;
using System.Text.Json;
using ClassCall.OfficeServer.Models;
using ClassCall.OfficeServer.Options;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace ClassCall.OfficeServer.Data;

public sealed class OfficeStore
{
    private readonly string _connectionString;
    private readonly string _databasePath;
    private readonly ILogger<OfficeStore> _logger;

    public OfficeStore(IOptions<OfficeServerOptions> options, IWebHostEnvironment environment, ILogger<OfficeStore> logger)
    {
        var dataDirectory = options.Value.ResolveDataDirectory(environment.ContentRootPath);
        _databasePath = Path.Combine(dataDirectory, "classcall.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            ForeignKeys = true,
            Pooling = true,
            DefaultTimeout = 5
        }.ToString();
        _logger = logger;
    }

    public string DatabasePath => _databasePath;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA foreign_keys = ON;
            CREATE TABLE IF NOT EXISTS server_metadata (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS devices (
                id TEXT PRIMARY KEY,
                remote_device_id TEXT NULL,
                name TEXT NOT NULL,
                host TEXT NOT NULL,
                port INTEGER NOT NULL,
                certificate_fingerprint TEXT NULL,
                protected_access_token TEXT NULL,
                is_paired INTEGER NOT NULL DEFAULT 0,
                is_online INTEGER NOT NULL DEFAULT 0,
                last_seen_utc TEXT NULL,
                last_error TEXT NULL,
                sort_order INTEGER NOT NULL DEFAULT 0,
                created_utc TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS ix_devices_endpoint ON devices(host, port);
            CREATE UNIQUE INDEX IF NOT EXISTS ix_devices_remote_device
                ON devices(remote_device_id) WHERE remote_device_id IS NOT NULL;
            CREATE INDEX IF NOT EXISTS ix_devices_sort ON devices(sort_order, name);

            CREATE TABLE IF NOT EXISTS senders (
                id TEXT PRIMARY KEY,
                display_name TEXT NOT NULL,
                sort_order INTEGER NOT NULL DEFAULT 0,
                is_enabled INTEGER NOT NULL DEFAULT 1,
                created_utc TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS ix_senders_name ON senders(display_name COLLATE NOCASE);

            CREATE TABLE IF NOT EXISTS templates (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                pattern TEXT NOT NULL,
                description TEXT NULL,
                default_severity TEXT NOT NULL,
                variables_json TEXT NOT NULL,
                sort_order INTEGER NOT NULL DEFAULT 0,
                is_enabled INTEGER NOT NULL DEFAULT 1,
                created_utc TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS announcements (
                event_id TEXT PRIMARY KEY,
                sender_id TEXT NULL,
                sender_display_name TEXT NULL,
                body_text TEXT NOT NULL,
                severity TEXT NOT NULL,
                template_id TEXT NULL,
                variables_json TEXT NOT NULL,
                issued_at_utc TEXT NOT NULL,
                expires_at_utc TEXT NOT NULL,
                browser_session_id TEXT NOT NULL,
                created_utc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_announcements_created ON announcements(created_utc DESC);

            CREATE TABLE IF NOT EXISTS announcement_targets (
                event_id TEXT NOT NULL,
                device_id TEXT NOT NULL,
                device_name TEXT NOT NULL,
                status TEXT NOT NULL,
                message TEXT NULL,
                updated_utc TEXT NOT NULL,
                accepted_at_utc TEXT NULL,
                mask_shown_at_utc TEXT NULL,
                overlay_shown_at_utc TEXT NULL,
                completed_at_utc TEXT NULL,
                PRIMARY KEY(event_id, device_id),
                FOREIGN KEY(event_id) REFERENCES announcements(event_id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS ix_targets_device ON announcement_targets(device_id, updated_utc DESC);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
        await SeedTemplatesAsync(connection, cancellationToken);
        _logger.LogInformation("SQLite 数据库已就绪: {DatabasePath}", _databasePath);
    }

    public async Task<string> GetOrCreateServerIdAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction();
        await using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT value FROM server_metadata WHERE key='server_id'";
        var current = await read.ExecuteScalarAsync(cancellationToken) as string;
        if (!string.IsNullOrWhiteSpace(current))
        {
            await transaction.CommitAsync(cancellationToken);
            return current;
        }

        var created = Guid.NewGuid().ToString("N");
        await using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT OR IGNORE INTO server_metadata(key,value) VALUES('server_id',$value)";
        insert.Parameters.AddWithValue("$value", created);
        await insert.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return created;
    }

    public async Task<IReadOnlyList<DeviceRecord>> GetDevicesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM devices ORDER BY sort_order, name COLLATE NOCASE";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var items = new List<DeviceRecord>();
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(ReadDevice(reader));
        }
        return items;
    }

    public async Task<DeviceRecord?> GetDeviceAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM devices WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadDevice(reader) : null;
    }

    public async Task<DeviceRecord> AddDeviceAsync(AddDeviceRequest request, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var record = new DeviceRecord(
            Guid.NewGuid().ToString("N"), null, request.Name.Trim(), request.Host.Trim(), request.Port,
            null, null, false, false, null, null, 0, now, now);
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO devices(id, remote_device_id, name, host, port, certificate_fingerprint,
                protected_access_token, is_paired, is_online, last_seen_utc, last_error, sort_order,
                created_utc, updated_utc)
            VALUES($id, NULL, $name, $host, $port, NULL, NULL, 0, 0, NULL, NULL, 0, $created, $updated)
            """;
        command.Parameters.AddWithValue("$id", record.Id);
        command.Parameters.AddWithValue("$name", record.Name);
        command.Parameters.AddWithValue("$host", record.Host);
        command.Parameters.AddWithValue("$port", record.Port);
        command.Parameters.AddWithValue("$created", ToDb(record.CreatedUtc));
        command.Parameters.AddWithValue("$updated", ToDb(record.UpdatedUtc));
        await command.ExecuteNonQueryAsync(cancellationToken);
        return record;
    }

    public async Task<DeviceRecord?> UpdateDeviceAsync(string id, UpdateDeviceRequest request, CancellationToken cancellationToken = default)
    {
        var existing = await GetDeviceAsync(id, cancellationToken);
        if (existing is null)
        {
            return null;
        }
        var name = string.IsNullOrWhiteSpace(request.Name) ? existing.Name : request.Name.Trim();
        var host = string.IsNullOrWhiteSpace(request.Host) ? existing.Host : request.Host.Trim();
        var port = request.Port ?? existing.Port;
        var sortOrder = request.SortOrder ?? existing.SortOrder;
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE devices
            SET name=$name, host=$host, port=$port, sort_order=$sort, updated_utc=$updated,
                is_online=CASE WHEN host <> $host OR port <> $port THEN 0 ELSE is_online END,
                last_error=CASE WHEN host <> $host OR port <> $port THEN '地址已更改，等待重新探测' ELSE last_error END
            WHERE id=$id
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$host", host);
        command.Parameters.AddWithValue("$port", port);
        command.Parameters.AddWithValue("$sort", sortOrder);
        command.Parameters.AddWithValue("$updated", ToDb(DateTimeOffset.UtcNow));
        var changed = await command.ExecuteNonQueryAsync(cancellationToken);
        return changed == 0 ? null : await GetDeviceAsync(id, cancellationToken);
    }

    public async Task<bool> DeleteDeviceAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM devices WHERE id=$id";
        command.Parameters.AddWithValue("$id", id);
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async Task<DevicePairingPersistenceResult> SetDevicePairingAsync(
        string id,
        string remoteDeviceId,
        string remoteName,
        string fingerprint,
        string protectedAccessToken,
        CancellationToken cancellationToken = default,
        bool replaceNameWithRemote = false)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction();

        var removedIds = new List<string>();
        await using (var findDuplicates = connection.CreateCommand())
        {
            findDuplicates.Transaction = transaction;
            findDuplicates.CommandText = """
                SELECT id FROM devices
                WHERE remote_device_id=$remoteId AND id<>$id
                """;
            findDuplicates.Parameters.AddWithValue("$remoteId", remoteDeviceId);
            findDuplicates.Parameters.AddWithValue("$id", id);
            await using var reader = await findDuplicates.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                removedIds.Add(reader.GetString(0));
            }
        }

        if (removedIds.Count > 0)
        {
            await using var removeDuplicates = connection.CreateCommand();
            removeDuplicates.Transaction = transaction;
            removeDuplicates.CommandText = """
                DELETE FROM devices WHERE remote_device_id=$remoteId AND id<>$id
                """;
            removeDuplicates.Parameters.AddWithValue("$remoteId", remoteDeviceId);
            removeDuplicates.Parameters.AddWithValue("$id", id);
            await removeDuplicates.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE devices SET remote_device_id=$remoteId,
                name=CASE WHEN $replaceName=1 OR trim(name)='' THEN $remoteName ELSE name END,
                certificate_fingerprint=$fingerprint, protected_access_token=$token,
                is_paired=1, is_online=1, last_seen_utc=$now, last_error=NULL, updated_utc=$now
            WHERE id=$id
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$remoteId", remoteDeviceId);
        command.Parameters.AddWithValue("$remoteName", remoteName);
        command.Parameters.AddWithValue("$replaceName", replaceNameWithRemote ? 1 : 0);
        command.Parameters.AddWithValue("$fingerprint", fingerprint);
        command.Parameters.AddWithValue("$token", protectedAccessToken);
        command.Parameters.AddWithValue("$now", ToDb(DateTimeOffset.UtcNow));
        if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new InvalidOperationException("待保存配对的本地设备记录已不存在。");
        }
        await transaction.CommitAsync(cancellationToken);
        var updated = await GetDeviceAsync(id, cancellationToken)
            ?? throw new InvalidOperationException("配对保存成功后无法读取设备记录。");
        return new DevicePairingPersistenceResult(updated, removedIds);
    }

    public async Task<bool> RevokeDeviceAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE devices SET remote_device_id=NULL, certificate_fingerprint=NULL,
                protected_access_token=NULL, is_paired=0, is_online=0,
                last_error='已在办公室端撤销配对', updated_utc=$now WHERE id=$id
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$now", ToDb(DateTimeOffset.UtcNow));
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async Task SetDeviceStatusAsync(string id, bool online, string? error, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE devices SET is_online=$online,
                last_seen_utc=CASE WHEN $online=1 THEN $now ELSE last_seen_utc END,
                last_error=$error, updated_utc=$now WHERE id=$id
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$online", online ? 1 : 0);
        command.Parameters.AddWithValue("$error", (object?)error ?? DBNull.Value);
        command.Parameters.AddWithValue("$now", ToDb(DateTimeOffset.UtcNow));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SenderRecord>> GetSendersAsync(bool includeDisabled = false, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT * FROM senders {(includeDisabled ? string.Empty : "WHERE is_enabled=1")} ORDER BY sort_order, display_name COLLATE NOCASE";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var items = new List<SenderRecord>();
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(ReadSender(reader));
        }
        return items;
    }

    public async Task<SenderRecord?> GetSenderAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM senders WHERE id=$id";
        command.Parameters.AddWithValue("$id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadSender(reader) : null;
    }

    public async Task<SenderRecord> UpsertSenderAsync(string? id, UpsertSenderRequest request, CancellationToken cancellationToken = default)
    {
        id ??= Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO senders(id, display_name, sort_order, is_enabled, created_utc, updated_utc)
            VALUES($id, $name, $sort, $enabled, $now, $now)
            ON CONFLICT(id) DO UPDATE SET display_name=excluded.display_name,
                sort_order=excluded.sort_order, is_enabled=excluded.is_enabled, updated_utc=excluded.updated_utc
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$name", request.DisplayName.Trim());
        command.Parameters.AddWithValue("$sort", request.SortOrder);
        command.Parameters.AddWithValue("$enabled", request.IsEnabled ? 1 : 0);
        command.Parameters.AddWithValue("$now", ToDb(now));
        await command.ExecuteNonQueryAsync(cancellationToken);
        return (await GetSenderAsync(id, cancellationToken))!;
    }

    public async Task<bool> DeleteSenderAsync(string id, CancellationToken cancellationToken = default)
        => await DeleteByIdAsync("senders", id, cancellationToken);

    public async Task<IReadOnlyList<TemplateRecord>> GetTemplatesAsync(bool includeDisabled = false, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT * FROM templates {(includeDisabled ? string.Empty : "WHERE is_enabled=1")} ORDER BY sort_order, name COLLATE NOCASE";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var items = new List<TemplateRecord>();
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(ReadTemplate(reader));
        }
        return items;
    }

    public async Task<TemplateRecord?> GetTemplateAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM templates WHERE id=$id";
        command.Parameters.AddWithValue("$id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadTemplate(reader) : null;
    }

    public async Task<TemplateRecord> UpsertTemplateAsync(string? id, UpsertTemplateRequest request, CancellationToken cancellationToken = default)
    {
        id ??= Guid.NewGuid().ToString("N");
        var severity = string.IsNullOrWhiteSpace(request.DefaultSeverity)
            ? AnnouncementSeverity.Normal
            : AnnouncementSeverityExtensions.ParseWireValue(request.DefaultSeverity);
        var now = DateTimeOffset.UtcNow;
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO templates(id, name, pattern, description, default_severity, variables_json,
                sort_order, is_enabled, created_utc, updated_utc)
            VALUES($id, $name, $pattern, $description, $severity, $variables, $sort, $enabled, $now, $now)
            ON CONFLICT(id) DO UPDATE SET name=excluded.name, pattern=excluded.pattern,
                description=excluded.description, default_severity=excluded.default_severity,
                variables_json=excluded.variables_json, sort_order=excluded.sort_order,
                is_enabled=excluded.is_enabled, updated_utc=excluded.updated_utc
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$name", request.Name.Trim());
        command.Parameters.AddWithValue("$pattern", request.Pattern.Trim());
        command.Parameters.AddWithValue("$description", (object?)request.Description?.Trim() ?? DBNull.Value);
        command.Parameters.AddWithValue("$severity", severity.ToWireValue());
        command.Parameters.AddWithValue("$variables", JsonSerializer.Serialize(request.Variables ?? Array.Empty<string>(), ModelJson.Options));
        command.Parameters.AddWithValue("$sort", request.SortOrder);
        command.Parameters.AddWithValue("$enabled", request.IsEnabled ? 1 : 0);
        command.Parameters.AddWithValue("$now", ToDb(now));
        await command.ExecuteNonQueryAsync(cancellationToken);
        return (await GetTemplateAsync(id, cancellationToken))!;
    }

    public async Task<bool> DeleteTemplateAsync(string id, CancellationToken cancellationToken = default)
        => await DeleteByIdAsync("templates", id, cancellationToken);

    public async Task<bool> CreateAnnouncementAsync(
        AnnouncementRecord announcement,
        IReadOnlyList<DeviceRecord> devices,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR IGNORE INTO announcements(event_id, sender_id, sender_display_name, body_text,
                severity, template_id, variables_json, issued_at_utc, expires_at_utc,
                browser_session_id, created_utc)
            VALUES($event, $senderId, $senderName, $body, $severity, $template, $variables,
                $issued, $expires, $session, $created)
            """;
        command.Parameters.AddWithValue("$event", announcement.EventId);
        command.Parameters.AddWithValue("$senderId", (object?)announcement.SenderId ?? DBNull.Value);
        command.Parameters.AddWithValue("$senderName", (object?)announcement.SenderDisplayName ?? DBNull.Value);
        command.Parameters.AddWithValue("$body", announcement.BodyText);
        command.Parameters.AddWithValue("$severity", announcement.Severity.ToWireValue());
        command.Parameters.AddWithValue("$template", (object?)announcement.TemplateId ?? DBNull.Value);
        command.Parameters.AddWithValue("$variables", JsonSerializer.Serialize(announcement.Variables, ModelJson.Options));
        command.Parameters.AddWithValue("$issued", ToDb(announcement.IssuedAtUtc));
        command.Parameters.AddWithValue("$expires", ToDb(announcement.ExpiresAtUtc));
        command.Parameters.AddWithValue("$session", announcement.BrowserSessionId);
        command.Parameters.AddWithValue("$created", ToDb(announcement.CreatedUtc));
        if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        foreach (var device in devices)
        {
            await using var target = connection.CreateCommand();
            target.Transaction = transaction;
            target.CommandText = """
                INSERT INTO announcement_targets(event_id, device_id, device_name, status, message, updated_utc)
                VALUES($event, $device, $name, 'pending', NULL, $updated)
                """;
            target.Parameters.AddWithValue("$event", announcement.EventId);
            target.Parameters.AddWithValue("$device", device.Id);
            target.Parameters.AddWithValue("$name", device.Name);
            target.Parameters.AddWithValue("$updated", ToDb(announcement.CreatedUtc));
            await target.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> UpdateTargetStatusAsync(
        string eventId,
        string deviceId,
        string status,
        string? message,
        DateTimeOffset? occurredAtUtc = null,
        CancellationToken cancellationToken = default)
    {
        var now = occurredAtUtc ?? DateTimeOffset.UtcNow;
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE announcement_targets SET status=$status, message=$message, updated_utc=$now,
                accepted_at_utc=CASE WHEN $status IN ('accepted','duplicate') THEN COALESCE(accepted_at_utc,$now) ELSE accepted_at_utc END,
                mask_shown_at_utc=CASE WHEN $status='maskShown' THEN COALESCE(mask_shown_at_utc,$now) ELSE mask_shown_at_utc END,
                overlay_shown_at_utc=CASE WHEN $status='overlayShown' THEN COALESCE(overlay_shown_at_utc,$now) ELSE overlay_shown_at_utc END,
                completed_at_utc=CASE WHEN $status IN ('completed','interrupted','failed','rejected','expired','invalid','unauthorized') THEN COALESCE(completed_at_utc,$now) ELSE completed_at_utc END
            WHERE event_id=$event AND device_id=$device
              AND (
                CASE $status
                    WHEN 'pending' THEN 0
                    WHEN 'accepted' THEN 1 WHEN 'duplicate' THEN 1
                    WHEN 'maskShown' THEN 2
                    WHEN 'overlayShown' THEN 3
                    WHEN 'completed' THEN 4 WHEN 'interrupted' THEN 4
                    WHEN 'failed' THEN 4 WHEN 'rejected' THEN 4
                    WHEN 'expired' THEN 4 WHEN 'invalid' THEN 4
                    WHEN 'unauthorized' THEN 4
                    ELSE -1
                END
              ) >= (
                CASE status
                    WHEN 'pending' THEN 0
                    WHEN 'accepted' THEN 1 WHEN 'duplicate' THEN 1
                    WHEN 'maskShown' THEN 2
                    WHEN 'overlayShown' THEN 3
                    WHEN 'completed' THEN 4 WHEN 'interrupted' THEN 4
                    WHEN 'failed' THEN 4 WHEN 'rejected' THEN 4
                    WHEN 'expired' THEN 4 WHEN 'invalid' THEN 4
                    WHEN 'unauthorized' THEN 4
                    ELSE 4
                END
              )
              AND (
                status NOT IN ('completed','interrupted','failed','rejected','expired','invalid','unauthorized')
                OR status=$status
              )
            """;
        command.Parameters.AddWithValue("$event", eventId);
        command.Parameters.AddWithValue("$device", deviceId);
        command.Parameters.AddWithValue("$status", status);
        command.Parameters.AddWithValue("$message", (object?)message ?? DBNull.Value);
        command.Parameters.AddWithValue("$now", ToDb(now));
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async Task<int> ExpireRecoverableTargetsAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE announcement_targets
            SET status='expired', message='服务器重启恢复时事件已过期。',
                updated_utc=$now, completed_at_utc=COALESCE(completed_at_utc,$now)
            WHERE status IN ('pending','accepted','maskShown','overlayShown')
              AND event_id IN (
                  SELECT event_id FROM announcements WHERE expires_at_utc <= $now
              )
            """;
        command.Parameters.AddWithValue("$now", ToDb(now));
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<RecoverableAnnouncement>> GetRecoverableAnnouncementsAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var eventIds = new List<string>();
        await using (var connection = await OpenAsync(cancellationToken))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT DISTINCT a.event_id
                FROM announcements a
                JOIN announcement_targets t ON t.event_id=a.event_id
                WHERE a.expires_at_utc > $now
                  AND t.status IN ('pending','accepted','maskShown','overlayShown')
                ORDER BY CASE a.severity
                    WHEN 'immediate' THEN 3
                    WHEN 'urgent' THEN 2
                    WHEN 'important' THEN 1
                    ELSE 0
                END DESC, a.created_utc
                """;
            command.Parameters.AddWithValue("$now", ToDb(now));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                eventIds.Add(reader.GetString(0));
            }
        }

        if (eventIds.Count == 0)
        {
            return [];
        }

        var devices = (await GetDevicesAsync(cancellationToken)).ToDictionary(device => device.Id, StringComparer.Ordinal);
        var result = new List<RecoverableAnnouncement>(eventIds.Count);
        foreach (var eventId in eventIds)
        {
            var history = await GetAnnouncementAsync(eventId, cancellationToken);
            if (history is null)
            {
                continue;
            }
            var targets = history.Targets
                .Where(target => IsRecoverableTargetStatus(target.Status))
                .ToArray();
            var targetDevices = targets
                .Select(target => devices.GetValueOrDefault(target.DeviceId))
                .Where(device => device is not null)
                .Cast<DeviceRecord>()
                .ToArray();
            result.Add(new RecoverableAnnouncement(history.Announcement, targets, targetDevices));
        }
        return result;
    }

    public async Task<AnnouncementHistoryItem?> GetAnnouncementAsync(string eventId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        AnnouncementRecord? announcement;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT * FROM announcements WHERE event_id=$event";
            command.Parameters.AddWithValue("$event", eventId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            announcement = await reader.ReadAsync(cancellationToken) ? ReadAnnouncement(reader) : null;
        }
        if (announcement is null)
        {
            return null;
        }
        var targets = await GetTargetsAsync(connection, eventId, cancellationToken);
        return new AnnouncementHistoryItem(announcement, targets);
    }

    public async Task<IReadOnlyList<AnnouncementHistoryItem>> GetHistoryAsync(int limit, CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, 500);
        await using var connection = await OpenAsync(cancellationToken);
        var announcements = new List<AnnouncementRecord>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT * FROM announcements ORDER BY created_utc DESC LIMIT $limit";
            command.Parameters.AddWithValue("$limit", limit);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                announcements.Add(ReadAnnouncement(reader));
            }
        }
        var result = new List<AnnouncementHistoryItem>(announcements.Count);
        foreach (var announcement in announcements)
        {
            result.Add(new AnnouncementHistoryItem(
                announcement,
                await GetTargetsAsync(connection, announcement.EventId, cancellationToken)));
        }
        return result;
    }

    private async Task<IReadOnlyList<AnnouncementTargetRecord>> GetTargetsAsync(
        SqliteConnection connection,
        string eventId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM announcement_targets WHERE event_id=$event ORDER BY device_name COLLATE NOCASE";
        command.Parameters.AddWithValue("$event", eventId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var targets = new List<AnnouncementTargetRecord>();
        while (await reader.ReadAsync(cancellationToken))
        {
            targets.Add(ReadTarget(reader));
        }
        return targets;
    }

    private async Task<bool> DeleteByIdAsync(string table, string id, CancellationToken cancellationToken)
    {
        if (table is not ("senders" or "templates"))
        {
            throw new ArgumentOutOfRangeException(nameof(table));
        }
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"DELETE FROM {table} WHERE id=$id";
        command.Parameters.AddWithValue("$id", id);
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static DeviceRecord ReadDevice(SqliteDataReader reader) => new(
        reader.GetString(reader.GetOrdinal("id")),
        GetNullableString(reader, "remote_device_id"),
        reader.GetString(reader.GetOrdinal("name")),
        reader.GetString(reader.GetOrdinal("host")),
        reader.GetInt32(reader.GetOrdinal("port")),
        GetNullableString(reader, "certificate_fingerprint"),
        GetNullableString(reader, "protected_access_token"),
        reader.GetInt32(reader.GetOrdinal("is_paired")) == 1,
        reader.GetInt32(reader.GetOrdinal("is_online")) == 1,
        GetNullableDate(reader, "last_seen_utc"),
        GetNullableString(reader, "last_error"),
        reader.GetInt32(reader.GetOrdinal("sort_order")),
        ParseDb(reader.GetString(reader.GetOrdinal("created_utc"))),
        ParseDb(reader.GetString(reader.GetOrdinal("updated_utc"))));

    private static SenderRecord ReadSender(SqliteDataReader reader) => new(
        reader.GetString(reader.GetOrdinal("id")),
        reader.GetString(reader.GetOrdinal("display_name")),
        reader.GetInt32(reader.GetOrdinal("sort_order")),
        reader.GetInt32(reader.GetOrdinal("is_enabled")) == 1,
        ParseDb(reader.GetString(reader.GetOrdinal("created_utc"))),
        ParseDb(reader.GetString(reader.GetOrdinal("updated_utc"))));

    private static TemplateRecord ReadTemplate(SqliteDataReader reader) => new(
        reader.GetString(reader.GetOrdinal("id")),
        reader.GetString(reader.GetOrdinal("name")),
        reader.GetString(reader.GetOrdinal("pattern")),
        GetNullableString(reader, "description"),
        AnnouncementSeverityExtensions.ParseWireValue(reader.GetString(reader.GetOrdinal("default_severity"))),
        JsonSerializer.Deserialize<List<string>>(reader.GetString(reader.GetOrdinal("variables_json")), ModelJson.Options) ?? [],
        reader.GetInt32(reader.GetOrdinal("sort_order")),
        reader.GetInt32(reader.GetOrdinal("is_enabled")) == 1,
        ParseDb(reader.GetString(reader.GetOrdinal("created_utc"))),
        ParseDb(reader.GetString(reader.GetOrdinal("updated_utc"))));

    private static AnnouncementRecord ReadAnnouncement(SqliteDataReader reader) => new(
        reader.GetString(reader.GetOrdinal("event_id")),
        GetNullableString(reader, "sender_id"),
        GetNullableString(reader, "sender_display_name"),
        reader.GetString(reader.GetOrdinal("body_text")),
        AnnouncementSeverityExtensions.ParseWireValue(reader.GetString(reader.GetOrdinal("severity"))),
        GetNullableString(reader, "template_id"),
        JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(reader.GetOrdinal("variables_json")), ModelJson.Options)
            ?? new Dictionary<string, string>(),
        ParseDb(reader.GetString(reader.GetOrdinal("issued_at_utc"))),
        ParseDb(reader.GetString(reader.GetOrdinal("expires_at_utc"))),
        reader.GetString(reader.GetOrdinal("browser_session_id")),
        ParseDb(reader.GetString(reader.GetOrdinal("created_utc"))));

    private static AnnouncementTargetRecord ReadTarget(SqliteDataReader reader) => new(
        reader.GetString(reader.GetOrdinal("event_id")),
        reader.GetString(reader.GetOrdinal("device_id")),
        reader.GetString(reader.GetOrdinal("device_name")),
        reader.GetString(reader.GetOrdinal("status")),
        GetNullableString(reader, "message"),
        ParseDb(reader.GetString(reader.GetOrdinal("updated_utc"))),
        GetNullableDate(reader, "accepted_at_utc"),
        GetNullableDate(reader, "mask_shown_at_utc"),
        GetNullableDate(reader, "overlay_shown_at_utc"),
        GetNullableDate(reader, "completed_at_utc"));

    private static string? GetNullableString(SqliteDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    private static DateTimeOffset? GetNullableDate(SqliteDataReader reader, string name)
    {
        var value = GetNullableString(reader, name);
        return value is null ? null : ParseDb(value);
    }

    private static string ToDb(DateTimeOffset value) => value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset ParseDb(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    private static async Task SeedTemplatesAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        const string seedMarker = "default_templates_seeded_v1";
        await using var transaction = connection.BeginTransaction();
        await using (var markerQuery = connection.CreateCommand())
        {
            markerQuery.Transaction = transaction;
            markerQuery.CommandText = "SELECT value FROM server_metadata WHERE key=$key";
            markerQuery.Parameters.AddWithValue("$key", seedMarker);
            if (await markerQuery.ExecuteScalarAsync(cancellationToken) is not null)
            {
                await transaction.CommitAsync(cancellationToken);
                return;
            }
        }

        var templates = new[]
        {
            new { Id = "teacher-student-place-task", Name = "老师叫学生前往", Pattern = "{老师}老师请{学生}前往{地点}，{事项}", Variables = new[] { "老师", "学生", "地点", "事项" }, Sort = 10 },
            new { Id = "student-place-task", Name = "学生前往", Pattern = "请{学生}前往{地点}，{事项}", Variables = new[] { "学生", "地点", "事项" }, Sort = 20 },
            new { Id = "group-assemble", Name = "集合通知", Pattern = "请{学生或小组}于{时间}到{地点}集合", Variables = new[] { "学生或小组", "时间", "地点" }, Sort = 30 },
            new { Id = "collect-item", Name = "领取物品", Pattern = "请{学生}到{地点}领取{物品}", Variables = new[] { "学生", "地点", "物品" }, Sort = 40 },
            new { Id = "return-place", Name = "立即返回", Pattern = "请{学生}立即返回{地点}", Variables = new[] { "学生", "地点" }, Sort = 50 },
            new { Id = "custom", Name = "自定义文本", Pattern = "{正文}", Variables = new[] { "正文" }, Sort = 60 }
        };
        var now = ToDb(DateTimeOffset.UtcNow);
        foreach (var item in templates)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR IGNORE INTO templates(id, name, pattern, description, default_severity,
                    variables_json, sort_order, is_enabled, created_utc, updated_utc)
                VALUES($id, $name, $pattern, NULL, 'normal', $variables, $sort, 1, $now, $now)
                """;
            command.Parameters.AddWithValue("$id", item.Id);
            command.Parameters.AddWithValue("$name", item.Name);
            command.Parameters.AddWithValue("$pattern", item.Pattern);
            command.Parameters.AddWithValue("$variables", JsonSerializer.Serialize(item.Variables, ModelJson.Options));
            command.Parameters.AddWithValue("$sort", item.Sort);
            command.Parameters.AddWithValue("$now", now);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var markSeeded = connection.CreateCommand())
        {
            markSeeded.Transaction = transaction;
            markSeeded.CommandText = "INSERT INTO server_metadata(key,value) VALUES($key,'1')";
            markSeeded.Parameters.AddWithValue("$key", seedMarker);
            await markSeeded.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    private static bool IsRecoverableTargetStatus(string status) =>
        status is "pending" or "accepted" or "maskShown" or "overlayShown";
}
