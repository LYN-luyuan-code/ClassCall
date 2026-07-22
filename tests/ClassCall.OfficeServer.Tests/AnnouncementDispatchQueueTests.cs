using ClassCall.OfficeServer.Models;
using ClassCall.OfficeServer.Services;

namespace ClassCall.OfficeServer.Tests;

public sealed class AnnouncementDispatchQueueTests
{
    [Fact]
    public async Task BufferedItemsAreReadBySeverityThenFifo()
    {
        var queue = new AnnouncementDispatchQueue();
        await queue.EnqueueAsync(Create("normal-0001", AnnouncementSeverity.Normal));
        await queue.EnqueueAsync(Create("urgent-0001", AnnouncementSeverity.Urgent));
        await queue.EnqueueAsync(Create("immediate-0001", AnnouncementSeverity.Immediate));
        await queue.EnqueueAsync(Create("important-0001", AnnouncementSeverity.Important));
        await queue.EnqueueAsync(Create("immediate-0002", AnnouncementSeverity.Immediate));

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var reader = queue.ReadAllAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
        var ids = new List<string>();
        for (var index = 0; index < 5; index++)
        {
            Assert.True(await reader.MoveNextAsync());
            ids.Add(reader.Current.Announcement.EventId);
        }

        Assert.Equal(
            ["immediate-0001", "immediate-0002", "urgent-0001", "important-0001", "normal-0001"],
            ids);
    }

    private static QueuedAnnouncement Create(string id, AnnouncementSeverity severity)
    {
        var now = DateTimeOffset.UtcNow;
        var announcement = new AnnouncementRecord(
            id, null, null, "测试", severity, null, new Dictionary<string, string>(),
            now, now.AddMinutes(5), "test-session", now);
        return new QueuedAnnouncement(announcement, []);
    }
}
