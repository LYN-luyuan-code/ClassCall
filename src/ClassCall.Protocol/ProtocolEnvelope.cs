using System.Text.Json;

namespace ClassCall.Protocol;

public sealed record ProtocolEnvelope(
    int Version,
    string Type,
    string RequestId,
    JsonElement Payload)
{
    public static ProtocolEnvelope Create<T>(string type, T payload, string? requestId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        return new ProtocolEnvelope(
            ProtocolConstants.Version,
            type,
            requestId ?? Guid.NewGuid().ToString("N"),
            JsonSerializer.SerializeToElement(payload, ProtocolJson.Options));
    }

    public T GetPayload<T>() =>
        Payload.Deserialize<T>(ProtocolJson.Options)
        ?? throw new JsonException($"消息 {Type} 的 payload 为空或格式不正确。");
}
