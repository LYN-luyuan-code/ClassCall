using System.Runtime.CompilerServices;
using ClassCall.OfficeServer.Models;

namespace ClassCall.OfficeServer.Services;

public sealed record QueuedAnnouncement(AnnouncementRecord Announcement, IReadOnlyList<DeviceRecord> Devices);

public sealed class AnnouncementDispatchQueue
{
    public const int Capacity = 256;

    private readonly object _gate = new();
    private readonly Queue<QueuedAnnouncement>[] _queues =
    [
        new(), // normal
        new(), // important
        new(), // urgent
        new()  // immediate
    ];
    private readonly SemaphoreSlim _items = new(0, Capacity);
    private readonly SemaphoreSlim _slots = new(Capacity, Capacity);

    public async ValueTask EnqueueAsync(QueuedAnnouncement item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var priority = (int)item.Announcement.Severity;
        if ((uint)priority >= (uint)_queues.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(item), "叫号权重超出队列支持范围。");
        }
        await _slots.WaitAsync(cancellationToken);
        lock (_gate)
        {
            _queues[priority].Enqueue(item);
        }
        _items.Release();
    }

    public async IAsyncEnumerable<QueuedAnnouncement> ReadAllAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        while (true)
        {
            await _items.WaitAsync(cancellationToken);
            QueuedAnnouncement item;
            lock (_gate)
            {
                item = DequeueHighestPriority();
            }
            _slots.Release();
            yield return item;
        }
    }

    private QueuedAnnouncement DequeueHighestPriority()
    {
        for (var index = _queues.Length - 1; index >= 0; index--)
        {
            if (_queues[index].TryDequeue(out var item))
            {
                return item;
            }
        }
        throw new InvalidOperationException("叫号队列计数与内部状态不一致。");
    }
}
