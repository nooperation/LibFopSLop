using System.Globalization;
using System.Text;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// One wearable asset as written by the viewer. The text format starts with `LLWearable version`,
    /// then name/description, permissions and sale blocks, a wearable type, saved visual parameters
    /// and a texture-index/UUID map (llwearable.cpp:208-470).
    /// </summary>
    public sealed record SecondLifeWearable(
        string Name,
        string Description,
        int Type,
        IReadOnlyDictionary<int, float> Parameters,
        IReadOnlyDictionary<int, Guid> Textures)
    {
        // indra/llappearance/llwearabletype.h: skirt is type 12 in the current viewer enum (gloves is 9).
        public const int SkirtType = 12;
        public const int AlphaType = 13;
        public const int TattooType = 14;
        public const int PhysicsType = 15;
        public const int UniversalType = 16;

        private const int MaximumTextures = 100;
        private const int MaximumParameters = 1000;

        public static SecondLifeWearable Parse(ReadOnlySpan<byte> asset)
        {
            var text = Encoding.UTF8.GetString(asset);
            using var reader = new StringReader(text);
            var first = ReadPopulatedLine(reader) ?? throw new InvalidDataException("The wearable asset is empty.");
            if (first.StartsWith("LLWearable version ", StringComparison.Ordinal) == false)
            {
                throw new InvalidDataException("The wearable asset has no version header.");
            }

            var name = reader.ReadLine() ?? string.Empty;
            var description = reader.ReadLine() ?? string.Empty;

            var typeLine = FindLine(reader, "type ");
            var type = ParseInt(typeLine, "type ");
            if (type is < 0 or > 16)
            {
                throw new InvalidDataException($"The wearable type {type} is invalid.");
            }

            var parameterLine = FindLine(reader, "parameters ");
            var parameterCount = ParseInt(parameterLine, "parameters ");
            if (parameterCount is < 0 or > MaximumParameters)
            {
                throw new InvalidDataException("The wearable parameter count is invalid.");
            }

            var parameters = new Dictionary<int, float>(parameterCount);
            for (var index = 0; index < parameterCount; index++)
            {
                var line = ReadPopulatedLine(reader) ?? throw new InvalidDataException("The wearable parameters are truncated.");
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2
                    || int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) == false
                    || float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var weight) == false
                    || float.IsFinite(weight) == false)
                {
                    throw new InvalidDataException("A wearable parameter line is invalid.");
                }

                parameters[id] = weight;
            }

            var textureLine = FindLine(reader, "textures ");
            var textureCount = ParseInt(textureLine, "textures ");
            if (textureCount is < 0 or > MaximumTextures)
            {
                throw new InvalidDataException("The wearable texture count is invalid.");
            }

            var textures = new Dictionary<int, Guid>(textureCount);
            for (var index = 0; index < textureCount; index++)
            {
                var line = ReadPopulatedLine(reader) ?? throw new InvalidDataException("The wearable textures are truncated.");
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2
                    || int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var textureIndex) == false
                    || textureIndex < 0
                    || textureIndex >= 43
                    || Guid.TryParse(parts[1], out var textureId) == false)
                {
                    throw new InvalidDataException("A wearable texture line is invalid.");
                }

                textures[textureIndex] = textureId;
            }

            return new SecondLifeWearable(
                name.TrimEnd('\r'),
                description.TrimEnd('\r'),
                type,
                parameters,
                textures);
        }

        private static string FindLine(StringReader reader, string prefix)
        {
            while (true)
            {
                var line = ReadPopulatedLine(reader);
                if (line is null)
                {
                    throw new InvalidDataException($"The wearable asset has no '{prefix.Trim()}' block.");
                }

                if (line.StartsWith(prefix, StringComparison.Ordinal) == true)
                {
                    return line;
                }
            }
        }

        private static int ParseInt(string line, string prefix)
        {
            var text = line[prefix.Length..].Trim();
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : throw new InvalidDataException($"The '{prefix.Trim()}' block is invalid.");
        }

        private static string? ReadPopulatedLine(StringReader reader)
        {
            while (reader.ReadLine() is { } line)
            {
                if (line.Length > 0)
                {
                    return line;
                }
            }

            return null;
        }
    }
}
