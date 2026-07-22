using System.Text.Json;
using ClassCall.Protocol;
using ClassCall.Protocol.Dtos;
using Microsoft.Extensions.Logging;

namespace ClassCall.ClassroomPlugin.Services;

/// <summary>
/// 仅保存恢复提醒所必需的最小信息。办公室 access token 会在进入本类前被清空，
/// inbox 文件最多保存 256 条、保留 24 小时，并通过临时文件替换保证原子写入。
/// </summary>
public sealed class ClassroomInboxStore
{
    public const int Capacity = 256;
    public static readonly TimeSpan Retention = TimeSpan.FromHours(24);

    private readonly object _gate = new();
    private readonly ILogger<ClassroomInboxStore> _logger;
    private readonly string _path;
    private List<PersistedInboxItem> _items;

    public ClassroomInboxStore(
        ClassroomSettingsStore settingsStore,
        ILogger<ClassroomInboxStore> logger)
    {
        _logger = logger;
        _path = Path.Combine(settingsStore.DataDirectory, "inbox.json");
        _items = Load();
    }

    public IReadOnlyList<RestoredAnnouncement> PrepareForStartup()
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            CleanupLocked(now);
            foreach (var item in _items.Where(item =>
                         item.State is AnnouncementStates.MaskShown or AnnouncementStates.OverlayShown))
            {
                item.State = AnnouncementStates.Interrupted;
                item.StateChangedAtUtc = now;
                item.Message = "ClassIsland 在提醒显示期间退出，已中断且不会重复播放。";
            }

            // 即使状态没有变化也重写一次，以清除旧版本或人工修改可能留下的 token。
            SaveLocked();

            return _items
                .Where(item => item.State == AnnouncementStates.Accepted)
                .OrderBy(item => item.ReceivedAtUtc)
                .Select(item => new RestoredAnnouncement(item.ServerId, item.Request))
                .ToArray();
        }
    }

    public InboxAcceptResult TryAccept(string serverId, AnnouncementRequestDto request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);
        ArgumentNullException.ThrowIfNull(request);

        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            var previousItems = CloneItems(_items);
            try
            {
                CleanupLocked(now);
                if (_items.Any(item =>
                        string.Equals(item.ServerId, serverId, StringComparison.Ordinal) &&
                        string.Equals(item.Request.EventId, request.EventId, StringComparison.Ordinal)))
                {
                    return InboxAcceptResult.Duplicate;
                }

                while (_items.Count >= Capacity)
                {
                    var removable = _items
                        .Where(item => item.State is not AnnouncementStates.Accepted and
                            not AnnouncementStates.MaskShown and
                            not AnnouncementStates.OverlayShown)
                        .MinBy(item => item.ReceivedAtUtc);
                    if (removable is null)
                    {
                        return InboxAcceptResult.Full;
                    }

                    _items.Remove(removable);
                }

                _items.Add(new PersistedInboxItem
                {
                    ServerId = serverId,
                    Request = Sanitize(request),
                    ReceivedAtUtc = now,
                    State = AnnouncementStates.Accepted,
                    StateChangedAtUtc = now
                });
                SaveLocked();
                return InboxAcceptResult.Accepted;
            }
            catch
            {
                _items = previousItems;
                throw;
            }
        }
    }

    public bool UpdateState(
        string serverId,
        string eventId,
        string state,
        DateTimeOffset occurredAtUtc,
        string? message = null)
    {
        lock (_gate)
        {
            var item = _items.FirstOrDefault(item =>
                string.Equals(item.ServerId, serverId, StringComparison.Ordinal) &&
                string.Equals(item.Request.EventId, eventId, StringComparison.Ordinal));
            if (item is null || !CanTransition(item.State, state))
            {
                return false;
            }

            var previousItems = CloneItems(_items);
            item.State = state;
            item.StateChangedAtUtc = occurredAtUtc;
            item.Message = message;
            try
            {
                CleanupLocked(DateTimeOffset.UtcNow);
                SaveLocked();
                return true;
            }
            catch
            {
                _items = previousItems;
                throw;
            }
        }
    }

    private List<PersistedInboxItem> Load()
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        try
        {
            var items = JsonSerializer.Deserialize<List<PersistedInboxItem>>(
                            File.ReadAllText(_path), JsonOptions())
                        ?? [];
            items = items.OfType<PersistedInboxItem>().ToList();
            foreach (var item in items.Where(item => item.Request is not null))
            {
                item.Request = Sanitize(item.Request);
            }

            return items
                .Where(IsStructurallyValid)
                .GroupBy(item => $"{item.ServerId}\n{item.Request.EventId}", StringComparer.Ordinal)
                .Select(group => group.MaxBy(item => item.StateChangedAtUtc)!)
                .OrderBy(item => item.ReceivedAtUtc)
                .TakeLast(Capacity)
                .ToList();
        }
        catch (Exception exception) when (
            exception is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogError(exception, "读取 ClassCall 持久 inbox 失败，将从空 inbox 启动。");
            return [];
        }
    }

    private bool CleanupLocked(DateTimeOffset now)
    {
        var removed = _items.RemoveAll(item => item.ReceivedAtUtc < now - Retention);
        return removed > 0;
    }

    private void SaveLocked()
    {
        // 防御性地再次移除 token，确保未来调用方的改动也不会把凭据写进磁盘。
        foreach (var item in _items)
        {
            item.Request = Sanitize(item.Request);
        }

        var temporaryPath = $"{_path}.tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(_items, JsonOptions()));
        File.Move(temporaryPath, _path, true);
    }

    private static bool CanTransition(string current, string next)
    {
        if (string.Equals(current, next, StringComparison.Ordinal))
        {
            return false;
        }

        if (current is AnnouncementStates.Completed or AnnouncementStates.Interrupted or
            AnnouncementStates.Failed or AnnouncementStates.Expired)
        {
            return false;
        }

        return (StateOrder(current), StateOrder(next)) switch
        {
            (var oldOrder, var newOrder) when newOrder >= oldOrder => true,
            _ => false
        };
    }

    private static int StateOrder(string state) => state switch
    {
        AnnouncementStates.Accepted => 0,
        AnnouncementStates.MaskShown => 1,
        AnnouncementStates.OverlayShown => 2,
        AnnouncementStates.Completed or AnnouncementStates.Interrupted or
            AnnouncementStates.Failed or AnnouncementStates.Expired => 3,
        _ => -1
    };

    private static bool IsStructurallyValid(PersistedInboxItem item) =>
        !string.IsNullOrWhiteSpace(item.ServerId) &&
        item.Request is not null &&
        !string.IsNullOrWhiteSpace(item.Request.EventId) &&
        !string.IsNullOrWhiteSpace(item.Request.Body) &&
        item.ReceivedAtUtc != default &&
        StateOrder(item.State) >= 0;

    private static AnnouncementRequestDto Sanitize(AnnouncementRequestDto request) =>
        request with { Token = string.Empty };

    private static List<PersistedInboxItem> CloneItems(List<PersistedInboxItem> items) =>
        items.Select(item => new PersistedInboxItem
        {
            ServerId = item.ServerId,
            Request = item.Request,
            ReceivedAtUtc = item.ReceivedAtUtc,
            State = item.State,
            StateChangedAtUtc = item.StateChangedAtUtc,
            Message = item.Message
        }).ToList();

    private static JsonSerializerOptions JsonOptions() => new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public sealed class PersistedInboxItem
    {
        public string ServerId { get; set; } = string.Empty;

        public AnnouncementRequestDto Request { get; set; } = new(
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            null,
            CallSeverity.Normal,
            DateTimeOffset.MinValue);

        public DateTimeOffset ReceivedAtUtc { get; set; }

        public string State { get; set; } = AnnouncementStates.Accepted;

        public DateTimeOffset StateChangedAtUtc { get; set; }

        public string? Message { get; set; }
    }
}

public enum InboxAcceptResult
{
    Accepted,
    Duplicate,
    Full
}

public sealed record RestoredAnnouncement(string ServerId, AnnouncementRequestDto Request);
