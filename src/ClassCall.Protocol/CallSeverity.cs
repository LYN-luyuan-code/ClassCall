using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClassCall.Protocol;

[JsonConverter(typeof(CallSeverityJsonConverter))]
public enum CallSeverity
{
    Normal = 0,
    Important = 1,
    Urgent = 2,
    Immediate = 3
}

public static class CallSeverityNames
{
    public const string Normal = "normal";
    public const string Important = "important";
    public const string Urgent = "urgent";
    public const string Immediate = "immediate";

    public static string ToProtocolString(this CallSeverity severity) => severity switch
    {
        CallSeverity.Normal => Normal,
        CallSeverity.Important => Important,
        CallSeverity.Urgent => Urgent,
        CallSeverity.Immediate => Immediate,
        _ => throw new ArgumentOutOfRangeException(nameof(severity), severity, "未知的叫号权重。")
    };

    public static bool TryParse(string? value, out CallSeverity severity)
    {
        severity = value switch
        {
            Normal => CallSeverity.Normal,
            Important => CallSeverity.Important,
            Urgent => CallSeverity.Urgent,
            Immediate => CallSeverity.Immediate,
            _ => (CallSeverity)(-1)
        };
        return Enum.IsDefined(severity);
    }
}

public sealed class CallSeverityJsonConverter : JsonConverter<CallSeverity>
{
    public override CallSeverity Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String ||
            !CallSeverityNames.TryParse(reader.GetString(), out var severity))
        {
            throw new JsonException("叫号权重必须是 normal、important、urgent 或 immediate。 ");
        }

        return severity;
    }

    public override void Write(Utf8JsonWriter writer, CallSeverity value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToProtocolString());
}
