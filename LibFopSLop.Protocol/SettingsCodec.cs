using System.Text;

namespace LibFopSLop.Protocol
{
    /// <summary>
    /// Environment settings assets. The viewer serializes <c>LLSettingsBase::getSettings()</c> with
    /// <c>LLSDSerialize::LLSD_NOTATION</c> (llsettingsvo.cpp:248-252), so the asset body is LLSD notation text with the
    /// <c>&lt;? llsd/notation ?&gt;</c> header. The root map carries a <c>type</c> of <c>sky</c>, <c>water</c> or <c>daycycle</c>.
    /// </summary>
    public static class SettingsCodec
    {
        public const int MaximumAssetBytes = 4 * 1024 * 1024;

        /// <summary>LLSettingsBase::FLAG_NOTRANS, which forbids transferring the settings item (llsettingsbase.cpp:65).</summary>
        public const uint NoTransferFlag = 1u << 2;

        /// <summary>Encodes a settings map as the LLSD notation body the viewer uploads.</summary>
        public static byte[] Encode(LlsdXml.Value settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (settings is LlsdXml.Map == false)
            {
                throw new ArgumentException("Settings assets must be an LLSD map.", nameof(settings));
            }

            var text = LlsdNotation.Write(settings);
            var bytes = new UTF8Encoding(false).GetBytes(text);
            if (bytes.Length > MaximumAssetBytes)
            {
                throw new ArgumentException("The settings asset exceeds four megabytes.", nameof(settings));
            }

            return bytes;
        }

        /// <summary>Decodes and validates a settings asset body.</summary>
        public static LlsdXml.Value Decode(ReadOnlyMemory<byte> payload)
        {
            if (payload.Length == 0 || payload.Length > MaximumAssetBytes)
            {
                throw Invalid("SettingsAssetSize");
            }

            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(payload.Span);
            }
            catch (ArgumentException)
            {
                throw Invalid("SettingsAssetNotText");
            }

            if (LlsdNotation.TryRead(text, out var value) == false)
            {
                throw Invalid("SettingsAssetNotLlsd");
            }

            if (value is not LlsdXml.Map map || ReadType(map) is null)
            {
                throw Invalid("SettingsAssetMissingType");
            }

            return value;
        }

        /// <summary>The settings type marker (sky, water or daycycle), or null when the map has none.</summary>
        public static string? ReadType(LlsdXml.Value value)
        {
            if (value is not LlsdXml.Map map || map.Entries.TryGetValue("type", out var type) == false
                || type is not LlsdXml.Scalar<string> { Data.Length: > 0 } text)
            {
                return null;
            }

            return text.Data;
        }

        /// <summary>The settings name used by the environment editor's inventory rename, or null when absent.</summary>
        public static string? ReadName(LlsdXml.Value value)
        {
            return value is LlsdXml.Map map && map.Entries.TryGetValue("name", out var name)
                && name is LlsdXml.Scalar<string> text && text.Data.Length > 0
                ? text.Data
                : null;
        }

        /// <summary>The settings flags integer; zero when absent or malformed.</summary>
        public static uint ReadFlags(LlsdXml.Value value)
        {
            if (value is not LlsdXml.Map map || map.Entries.TryGetValue("flags", out var flags) == false)
            {
                return 0;
            }

            return flags switch
            {
                LlsdXml.Scalar<int> number => unchecked((uint)number.Data),
                LlsdXml.Scalar<uint> number => number.Data,
                LlsdXml.Scalar<string> text when uint.TryParse(text.Data, out var parsed) => parsed,
                _ => 0,
            };
        }

        /// <summary>Returns a copy of the map with one string value replaced, leaving every other entry untouched.</summary>
        public static LlsdXml.Map WithString(LlsdXml.Map map, string key, string value)
        {
            ArgumentNullException.ThrowIfNull(map);
            ArgumentException.ThrowIfNullOrEmpty(key);
            ArgumentNullException.ThrowIfNull(value);
            var entries = new Dictionary<string, LlsdXml.Value>(map.Entries, StringComparer.Ordinal)
            {
                [key] = new LlsdXml.Scalar<string>(value),
            };
            return new LlsdXml.Map(entries);
        }

        private static FormatException Invalid(string code)
        {
            return new FormatException("Invalid settings asset: " + code + ".");
        }
    }
}
