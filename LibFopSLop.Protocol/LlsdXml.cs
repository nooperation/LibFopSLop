using System.Xml;
using System.Xml.Linq;

namespace LibFopSLop.Protocol
{
    /// <summary>Reads LLSD XML values from a loaded document. Not an XML-RPC parser.</summary>
    public static class LlsdXml
    {
        public const string MediaType = "application/llsd+xml";
        private const int MaxDepth = 32;

        public abstract record Value
        {
            public sealed override string ToString() => GetType().Name;
        }

        public sealed record Map(IReadOnlyDictionary<string, Value> Entries) : Value;
        public sealed record Array(IReadOnlyList<Value> Items) : Value;
        public sealed record Scalar<T>(T Data) : Value;
        public sealed record Undefined : Value;

        public enum ParseError
        {
            InvalidEnvelope,
            InvalidKey,
            MissingValue,
            InvalidValue,
            TooDeep,
        }

        public sealed class ParseException : FormatException
        {
            internal ParseException(ParseError error) : base($"Invalid LLSD XML: {error}.")
            {
                Error = error;
            }

            public ParseError Error { get; }
        }

        public static string WriteStringArray(params string[] items)
        {
            var array = new XElement("array", items.Select(item => new XElement("string", item)));
            return new XElement("llsd", array).ToString(SaveOptions.DisableFormatting);
        }

        public static Value Read(XDocument document)
        {
            ArgumentNullException.ThrowIfNull(document);
            if (document.Root is not { } root || root.Name != "llsd" || !HasOnlyChildElements(root))
            {
                throw new ParseException(ParseError.InvalidEnvelope);
            }

            using var children = root.Elements().GetEnumerator();
            if (!children.MoveNext())
            {
                throw new ParseException(ParseError.InvalidEnvelope);
            }

            var value = children.Current;
            if (children.MoveNext())
            {
                throw new ParseException(ParseError.InvalidEnvelope);
            }

            return ReadValue(value, 0);
        }

        private static Value ReadValue(XElement element, int depth)
        {
            if (depth >= MaxDepth)
            {
                throw new ParseException(ParseError.TooDeep);
            }

            if (element.Name.Namespace != XNamespace.None)
            {
                throw new ParseException(ParseError.InvalidValue);
            }

            if (element.Name.LocalName is "map" or "array")
            {
                if (!HasOnlyChildElements(element))
                {
                    throw new ParseException(ParseError.InvalidValue);
                }

                return element.Name == "map"
                    ? ReadMap(element, depth)
                    : new Array(System.Array.AsReadOnly(element.Elements().Select(child => ReadValue(child, depth + 1)).ToArray()));
            }

            if (element.HasElements)
            {
                throw new ParseException(ParseError.InvalidValue);
            }

            var text = element.Value;
            try
            {
                return element.Name.LocalName switch
                {
                    "undef" when string.IsNullOrWhiteSpace(text) => new Undefined(),
                    "string" => new Scalar<string>(text),
                    "boolean" => new Scalar<bool>(text.Length != 0 && XmlConvert.ToBoolean(text)),
                    "integer" => new Scalar<int>(text.Length == 0 ? 0 : XmlConvert.ToInt32(text)),
                    "real" => new Scalar<double>(text.Length == 0 ? 0 : XmlConvert.ToDouble(text)),
                    "uuid" => new Scalar<Guid>(text.Length == 0 ? Guid.Empty : Guid.ParseExact(text, "D")),
                    "date" => new Scalar<DateTimeOffset>(text.Length == 0 ? DateTimeOffset.UnixEpoch : XmlConvert.ToDateTimeOffset(text)),
                    "uri" => new Scalar<Uri>(new Uri(text, UriKind.RelativeOrAbsolute)),
                    "binary" when (string?)element.Attribute("encoding") is null or "base64" =>
                        new Scalar<ReadOnlyMemory<byte>>(Convert.FromBase64String(text)),
                    _ => throw new ParseException(ParseError.InvalidValue),
                };
            }
            catch (Exception error) when (error is (FormatException and not ParseException) or OverflowException or ArgumentException)
            {
                throw new ParseException(ParseError.InvalidValue);
            }
        }

        private static Map ReadMap(XElement map, int depth)
        {
            var entries = new Dictionary<string, Value>(StringComparer.Ordinal);
            using var children = map.Elements().GetEnumerator();
            while (children.MoveNext())
            {
                var key = children.Current;
                if (key.Name != "key" || key.HasElements || entries.ContainsKey(key.Value))
                {
                    throw new ParseException(ParseError.InvalidKey);
                }

                if (!children.MoveNext())
                {
                    throw new ParseException(ParseError.MissingValue);
                }

                entries.Add(key.Value, ReadValue(children.Current, depth + 1));
            }

            return new Map(entries.AsReadOnly());
        }

        private static bool HasOnlyChildElements(XElement element)
        {
            return element.Nodes().OfType<XText>().All(text => string.IsNullOrWhiteSpace(text.Value));
        }
    }
}
