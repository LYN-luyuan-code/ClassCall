using System.Buffers.Binary;
using System.Text.Json;

namespace ClassCall.Protocol.Transport;

public sealed class LengthPrefixedJsonConnection : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private int _disposed;

    public LengthPrefixedJsonConnection(Stream stream, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanWrite)
        {
            throw new ArgumentException("协议流必须同时可读、可写。", nameof(stream));
        }

        _stream = stream;
        _leaveOpen = leaveOpen;
    }

    public async ValueTask<ProtocolEnvelope?> ReadAsync(CancellationToken cancellationToken = default)
    {
        var prefix = new byte[sizeof(int)];
        if (!await ReadExactlyOrEndAsync(prefix, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var length = BinaryPrimitives.ReadInt32BigEndian(prefix);
        if (length <= 0 || length > ProtocolConstants.MaximumFrameLength)
        {
            throw new InvalidDataException($"帧长度 {length} 无效，最大允许 {ProtocolConstants.MaximumFrameLength} 字节。 ");
        }

        var body = new byte[length];
        if (!await ReadExactlyOrEndAsync(body, cancellationToken).ConfigureAwait(false))
        {
            throw new EndOfStreamException("JSON 帧尚未接收完整，连接已关闭。 ");
        }

        return JsonSerializer.Deserialize<ProtocolEnvelope>(body, ProtocolJson.Options)
               ?? throw new JsonException("协议帧不能是 null。 ");
    }

    public async ValueTask WriteAsync(ProtocolEnvelope envelope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var body = JsonSerializer.SerializeToUtf8Bytes(envelope, ProtocolJson.Options);
        if (body.Length > ProtocolConstants.MaximumFrameLength)
        {
            throw new InvalidDataException($"JSON 帧超过 {ProtocolConstants.MaximumFrameLength} 字节上限。 ");
        }

        var prefix = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(prefix, body.Length);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(prefix, cancellationToken).ConfigureAwait(false);
            await _stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async ValueTask<bool> ReadExactlyOrEndAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await _stream.ReadAsync(buffer[offset..], cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                if (offset == 0)
                {
                    return false;
                }

                throw new EndOfStreamException("帧尚未接收完整，连接已关闭。 ");
            }

            offset += read;
        }

        return true;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _writeLock.Dispose();
        if (!_leaveOpen)
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
        }
    }
}
