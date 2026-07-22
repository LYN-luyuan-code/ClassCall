using System.Collections.Concurrent;
using System.Threading.Channels;
using ClassCall.OfficeServer.Models;

namespace ClassCall.OfficeServer.Events;

public sealed class ServerEventHub
{
    private readonly ConcurrentDictionary<Guid, Channel<ServerEvent>> _subscribers = new();

    public EventSubscription Subscribe()
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<ServerEvent>(new BoundedChannelOptions(128)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });
        _subscribers[id] = channel;
        return new EventSubscription(id, channel.Reader, this);
    }

    public void Publish(string type, object data)
    {
        var item = new ServerEvent(type, DateTimeOffset.UtcNow, data);
        foreach (var channel in _subscribers.Values)
        {
            channel.Writer.TryWrite(item);
        }
    }

    private void Unsubscribe(Guid id)
    {
        if (_subscribers.TryRemove(id, out var channel))
        {
            channel.Writer.TryComplete();
        }
    }

    public sealed class EventSubscription(Guid id, ChannelReader<ServerEvent> reader, ServerEventHub owner) : IDisposable
    {
        public ChannelReader<ServerEvent> Reader { get; } = reader;
        public void Dispose() => owner.Unsubscribe(id);
    }
}
