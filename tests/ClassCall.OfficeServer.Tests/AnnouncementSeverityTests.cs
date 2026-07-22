using ClassCall.OfficeServer.Models;

namespace ClassCall.OfficeServer.Tests;

public sealed class AnnouncementSeverityTests
{
    [Theory]
    [InlineData("normal", AnnouncementSeverity.Normal)]
    [InlineData("important", AnnouncementSeverity.Important)]
    [InlineData("urgent", AnnouncementSeverity.Urgent)]
    [InlineData("immediate", AnnouncementSeverity.Immediate)]
    public void WireValuesRoundTrip(string wireValue, AnnouncementSeverity expected)
    {
        Assert.Equal(expected, AnnouncementSeverityExtensions.ParseWireValue(wireValue));
        Assert.Equal(wireValue, expected.ToWireValue());
    }

    [Fact]
    public void UnknownWireValueIsRejected() =>
        Assert.Throws<ArgumentException>(() => AnnouncementSeverityExtensions.ParseWireValue("critical"));
}
