using System.Text.Json;
using ClassCall.Protocol.Dtos;

namespace ClassCall.Protocol.Tests;

public sealed class CallSeverityTests
{
    [Theory]
    [InlineData(CallSeverity.Normal, "normal")]
    [InlineData(CallSeverity.Important, "important")]
    [InlineData(CallSeverity.Urgent, "urgent")]
    [InlineData(CallSeverity.Immediate, "immediate")]
    public void Severity_UsesStableProtocolString(CallSeverity severity, string expected)
    {
        var dto = new AnnouncementRequestDto(
            "office", "token", "event", "body", null, severity, DateTimeOffset.UnixEpoch);

        var json = JsonSerializer.Serialize(dto, ProtocolJson.Options);

        Assert.Contains($"\"severity\":\"{expected}\"", json, StringComparison.Ordinal);
        Assert.Equal(severity,
            JsonSerializer.Deserialize<AnnouncementRequestDto>(json, ProtocolJson.Options)!.Severity);
    }

    [Fact]
    public void Severity_RejectsUnknownString()
    {
        const string json = """
                            {"serverId":"office","token":"token","eventId":"event","body":"body","severity":"critical","sentAtUtc":"1970-01-01T00:00:00+00:00"}
                            """;

        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<AnnouncementRequestDto>(json, ProtocolJson.Options));
    }
}
