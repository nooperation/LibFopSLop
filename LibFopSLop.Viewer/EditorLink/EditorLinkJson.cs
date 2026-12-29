using System.Text.Json;
using System.Text.Json.Nodes;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.EditorLink
{
    /// <summary>Reads what another program sent, which may be anything.</summary>
    internal static class EditorLinkJson
    {
        public static string Text(JsonObject source, string name) =>
            source.TryGetPropertyValue(name, out var node) && node is JsonValue value && value.TryGetValue<string>(out var text) ? text : string.Empty;

        /// <summary>Null when it is not there.</summary>
        public static string? OptionalText(JsonObject source, string name) =>
            source.TryGetPropertyValue(name, out var node) && node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

        public static bool? Flag(JsonObject source, string name) =>
            source.TryGetPropertyValue(name, out var node) && node is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;

        public static uint? Mask(JsonObject source, string name) =>
            source.TryGetPropertyValue(name, out var node) && node is JsonValue value && value.GetValueKind() == JsonValueKind.Number
                && value.TryGetValue<double>(out var number) && number is >= int.MinValue and <= uint.MaxValue
                ? unchecked((uint)(long)number)
                : null;

        public static Guid Id(JsonObject source, string name)
        {
            return Guid.TryParse(Text(source, name), out var id) && id != Guid.Empty
                ? id
                : throw new EditorLinkException(EditorLinkException.InvalidParams, $"{name} is required");
        }

        /// <summary>LLSD as the official viewer writes it in JSON (LlsdToJson, llcorehttp/llsdjson.cpp).</summary>
        public static JsonNode? FromLlsd(LlsdXml.Value value)
        {
            switch (value)
            {
                case LlsdXml.Map map:
                    var entries = new JsonObject();
                    foreach (var (key, entry) in map.Entries)
                    {
                        entries[key] = FromLlsd(entry);
                    }

                    return entries;
                case LlsdXml.Array array:
                    return new JsonArray([.. array.Items.Select(FromLlsd)]);
                case LlsdXml.Scalar<string> text:
                    return text.Data;
                case LlsdXml.Scalar<int> number:
                    return number.Data;
                case LlsdXml.Scalar<uint> number:
                    return number.Data;
                case LlsdXml.Scalar<bool> flag:
                    return flag.Data;
                case LlsdXml.Scalar<double> real:
                    return double.IsFinite(real.Data) ? real.Data : 0;
                case LlsdXml.Scalar<Guid> id:
                    return id.Data.ToString("D");
                case LlsdXml.Scalar<DateTimeOffset> date:
                    return date.Data.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
                case LlsdXml.Scalar<Uri> address:
                    return address.Data.OriginalString;
                case LlsdXml.Scalar<ReadOnlyMemory<byte>> bytes:
                    return Convert.ToBase64String(bytes.Data.Span);
                default:
                    return null;
            }
        }
    }
}
