using System.Buffers.Binary;
using ClassCall.Protocol.Dtos;
using ClassCall.Protocol.Transport;

namespace ClassCall.Protocol.Tests;

public sealed class LengthPrefixedJsonConnectionTests
{
    [Fact]
    public async Task Frame_RoundTripsWithBigEndianLengthPrefix()
    {
        await using var stream = new MemoryStream();
        await using (var writer = new LengthPrefixedJsonConnection(stream, leaveOpen: true))
        {
            await writer.WriteAsync(ProtocolEnvelope.Create(
                MessageTypes.Health,
                new HealthRequestDto("office", "token"),
                "request-1"));
        }

        var bytes = stream.ToArray();
        Assert.Equal(bytes.Length - sizeof(int), BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(0, sizeof(int))));

        stream.Position = 0;
        await using var reader = new LengthPrefixedJsonConnection(stream, leaveOpen: true);
        var envelope = await reader.ReadAsync();

        Assert.NotNull(envelope);
        Assert.Equal(MessageTypes.Health, envelope.Type);
        Assert.Equal("request-1", envelope.RequestId);
        Assert.Equal("office", envelope.GetPayload<HealthRequestDto>().ServerId);
    }

    [Fact]
    public async Task Read_ReturnsNullAtCleanEndOfStream()
    {
        await using var stream = new MemoryStream();
        await using var connection = new LengthPrefixedJsonConnection(stream, leaveOpen: true);

        Assert.Null(await connection.ReadAsync());
    }

    [Fact]
    public async Task Read_RejectsOversizedFrameBeforeAllocation()
    {
        var prefix = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(prefix, ProtocolConstants.MaximumFrameLength + 1);
        await using var stream = new MemoryStream(prefix);
        await using var connection = new LengthPrefixedJsonConnection(stream, leaveOpen: true);

        await Assert.ThrowsAsync<InvalidDataException>(async () => await connection.ReadAsync());
    }

    [Fact]
    public async Task Read_RejectsTruncatedFrame()
    {
        var bytes = new byte[sizeof(int) + 2];
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(0, sizeof(int)), 10);
        await using var stream = new MemoryStream(bytes);
        await using var connection = new LengthPrefixedJsonConnection(stream, leaveOpen: true);

        await Assert.ThrowsAsync<EndOfStreamException>(async () => await connection.ReadAsync());
    }
}
