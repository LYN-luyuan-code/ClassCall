using ClassCall.OfficeServer.Data;
using ClassCall.OfficeServer.Models;
using ClassCall.OfficeServer.Options;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ClassCall.OfficeServer.Tests;

public sealed class OfficeStoreTests : IAsyncLifetime
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "classcall-tests", Guid.NewGuid().ToString("N"));
    private OfficeStore _store = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_directory);
        var options = Microsoft.Extensions.Options.Options.Create(new OfficeServerOptions { DataDirectory = _directory });
        _store = new OfficeStore(options, new TestEnvironment(_directory), NullLogger<OfficeStore>.Instance);
        await _store.InitializeAsync();
    }

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
        return Task.CompletedTask;
    }

    [Fact]
    public async Task InitializationSeedsHumanReadableTemplatesAndStableServerId()
    {
        var templates = await _store.GetTemplatesAsync();
        Assert.Contains(templates, template => template.Pattern.Contains("{学生}"));
        Assert.Equal(await _store.GetOrCreateServerIdAsync(), await _store.GetOrCreateServerIdAsync());
    }

    [Fact]
    public async Task DeletedBuiltInTemplateStaysDeletedAfterReinitialization()
    {
        Assert.True(await _store.DeleteTemplateAsync("student-place-task"));

        await _store.InitializeAsync();

        Assert.Null(await _store.GetTemplateAsync("student-place-task"));
    }

    [Fact]
    public async Task AnnouncementEventIdIsAnIdempotencyKeyAcrossMultipleTargets()
    {
        var first = await _store.AddDeviceAsync(new AddDeviceRequest("1班", "192.168.1.101", 45821));
        var second = await _store.AddDeviceAsync(new AddDeviceRequest("2班", "192.168.1.102", 45821));
        var now = DateTimeOffset.UtcNow;
        var announcement = new AnnouncementRecord(
            "event-test-0001", null, null, "请张同学到办公室", AnnouncementSeverity.Important,
            null, new Dictionary<string, string>(), now, now.AddMinutes(5), "browser-a", now);

        Assert.True(await _store.CreateAnnouncementAsync(announcement, [first, second]));
        Assert.False(await _store.CreateAnnouncementAsync(announcement, [first, second]));

        var saved = await _store.GetAnnouncementAsync(announcement.EventId);
        Assert.NotNull(saved);
        Assert.Equal(2, saved.Targets.Count);
        Assert.All(saved.Targets, target => Assert.Equal("pending", target.Status));
    }

    [Fact]
    public async Task DeviceEndpointMustBeUnique()
    {
        await _store.AddDeviceAsync(new AddDeviceRequest("1班", "classroom.local", 45821));
        await Assert.ThrowsAsync<SqliteException>(() =>
            _store.AddDeviceAsync(new AddDeviceRequest("重复", "classroom.local", 45821)));
    }

    [Fact]
    public async Task RepairingTheSamePhysicalDeviceAtomicallyRemovesTheStaleLocalRecord()
    {
        var stale = await _store.AddDeviceAsync(new AddDeviceRequest("旧记录", "192.168.1.10", 45821));
        var current = await _store.AddDeviceAsync(new AddDeviceRequest("新记录", "192.168.1.11", 45821));
        await _store.SetDevicePairingAsync(stale.Id, "physical-device-1", "1班", "aa", "old-token");

        var result = await _store.SetDevicePairingAsync(
            current.Id, "physical-device-1", "1班", "bb", "new-token");

        Assert.Contains(stale.Id, result.RemovedDuplicateDeviceIds);
        Assert.Null(await _store.GetDeviceAsync(stale.Id));
        var saved = await _store.GetDeviceAsync(current.Id);
        Assert.NotNull(saved);
        Assert.Equal("physical-device-1", saved.RemoteDeviceId);
        Assert.Equal("new-token", saved.ProtectedAccessToken);
    }

    [Fact]
    public async Task PairingCanAdoptClassroomNameWhenQuickPairNameWasOmitted()
    {
        var device = await _store.AddDeviceAsync(
            new AddDeviceRequest("192.168.1.31", "192.168.1.31", 45871));

        var result = await _store.SetDevicePairingAsync(
            device.Id,
            "physical-device-1",
            "1班",
            "aabb",
            "protected-token",
            replaceNameWithRemote: true);

        Assert.Equal("1班", result.Device.Name);
    }

    [Fact]
    public async Task LocalRevokeClearsEveryCredentialAndPinnedIdentityField()
    {
        var device = await _store.AddDeviceAsync(new AddDeviceRequest("1班", "192.168.1.10", 45821));
        await _store.SetDevicePairingAsync(device.Id, "physical-device-1", "1班", "aabb", "protected-token");

        Assert.True(await _store.RevokeDeviceAsync(device.Id));

        var revoked = await _store.GetDeviceAsync(device.Id);
        Assert.NotNull(revoked);
        Assert.False(revoked.IsPaired);
        Assert.Null(revoked.RemoteDeviceId);
        Assert.Null(revoked.CertificateFingerprint);
        Assert.Null(revoked.ProtectedAccessToken);
    }

    [Fact]
    public async Task TargetStatusNeverMovesBackwardOrChangesAfterAConflictingTerminalState()
    {
        var device = await _store.AddDeviceAsync(new AddDeviceRequest("1班", "192.168.1.10", 45821));
        var now = DateTimeOffset.UtcNow;
        var announcement = new AnnouncementRecord(
            "event-monotonic-01", null, null, "测试", AnnouncementSeverity.Normal,
            null, new Dictionary<string, string>(), now, now.AddMinutes(5), "browser-a", now);
        Assert.True(await _store.CreateAnnouncementAsync(announcement, [device]));

        Assert.True(await _store.UpdateTargetStatusAsync(announcement.EventId, device.Id, "overlayShown", "已显示", now.AddSeconds(2)));
        Assert.False(await _store.UpdateTargetStatusAsync(announcement.EventId, device.Id, "accepted", "迟到回执", now.AddSeconds(3)));
        Assert.Equal("overlayShown", (await _store.GetAnnouncementAsync(announcement.EventId))!.Targets.Single().Status);

        Assert.True(await _store.UpdateTargetStatusAsync(announcement.EventId, device.Id, "failed", "终态失败", now.AddSeconds(4)));
        Assert.False(await _store.UpdateTargetStatusAsync(announcement.EventId, device.Id, "completed", "冲突终态", now.AddSeconds(5)));
        var target = (await _store.GetAnnouncementAsync(announcement.EventId))!.Targets.Single();
        Assert.Equal("failed", target.Status);
        Assert.Equal("终态失败", target.Message);
    }

    [Fact]
    public async Task StartupRecoveryExpiresOldTargetsAndReturnsOnlyLiveOutboxItems()
    {
        var device = await _store.AddDeviceAsync(new AddDeviceRequest("1班", "192.168.1.10", 45821));
        await _store.SetDevicePairingAsync(device.Id, "physical-device-1", "1班", "aabb", "protected-token");
        var now = DateTimeOffset.UtcNow;
        var expired = new AnnouncementRecord(
            "event-expired-01", null, null, "过期", AnnouncementSeverity.Normal,
            null, new Dictionary<string, string>(), now.AddMinutes(-5), now.AddMinutes(-1), "browser-a", now.AddMinutes(-5));
        var live = new AnnouncementRecord(
            "event-recover-01", null, null, "恢复", AnnouncementSeverity.Immediate,
            null, new Dictionary<string, string>(), now, now.AddMinutes(5), "browser-a", now);
        Assert.True(await _store.CreateAnnouncementAsync(expired, [device]));
        Assert.True(await _store.CreateAnnouncementAsync(live, [device]));
        await _store.UpdateTargetStatusAsync(live.EventId, device.Id, "maskShown", null, now.AddSeconds(1));

        Assert.Equal(1, await _store.ExpireRecoverableTargetsAsync(now));
        var recoverable = await _store.GetRecoverableAnnouncementsAsync(now);

        Assert.Single(recoverable);
        Assert.Equal(live.EventId, recoverable[0].Announcement.EventId);
        Assert.Equal("maskShown", recoverable[0].Targets.Single().Status);
        Assert.Equal("expired", (await _store.GetAnnouncementAsync(expired.EventId))!.Targets.Single().Status);
    }

    private sealed class TestEnvironment(string contentRoot) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "ClassCall.OfficeServer.Tests";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = contentRoot;
        public string EnvironmentName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = contentRoot;
        public IFileProvider ContentRootFileProvider { get; set; } = new PhysicalFileProvider(contentRoot);
    }
}
