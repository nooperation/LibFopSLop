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
        /// <summary>The avatar_lad wearable_definition_version a save writes (LLViewerWearable::copyDataFrom).</summary>
        public const int CurrentDefinitionVersion = 22;

        // indra/llappearance/llwearabletype.h: skirt is type 12 in the current viewer enum (gloves is 9).
        public const int SkirtType = 12;
        public const int AlphaType = 13;
        public const int TattooType = 14;
        public const int PhysicsType = 15;
        public const int UniversalType = 16;

        private const int MaximumTextures = 100;
        private const int MaximumParameters = 1000;

        /// <summary>
        /// A brand-new wearable (LLWearableList::createNewWearable, llwearablelist.cpp:254-284): the type's "New ..." name,
        /// default params and textures (filled in by <see cref="Write"/>), and permissions created and owned by
        /// <paramref name="creatorId"/> with masks PERM_ALL / PERM_ALL / none / none / PERM_MOVE | PERM_TRANSFER.
        /// </summary>
        public static SecondLifeWearable CreateNew(int type, Guid creatorId)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(type, 0);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(type, SecondLifeWearableTypes.Count);
            var creator = creatorId.ToString("D");
            var blocks = "\tpermissions 0\n\t{\n\t\tbase_mask\t7fffffff\n\t\towner_mask\t7fffffff\n\t\tgroup_mask\t00000000\n"
                + "\t\teveryone_mask\t00000000\n\t\tnext_owner_mask\t00082000\n"
                + $"\t\tcreator_id\t{creator}\n\t\towner_id\t{creator}\n"
                + "\t\tlast_owner_id\t00000000-0000-0000-0000-000000000000\n\t\tgroup_id\t00000000-0000-0000-0000-000000000000\n"
                + "\t}\n\tsale_info\t0\n\t{\n\t\tsale_type\tnot\n\t\tsale_price\t10\n\t}\n";
            return new SecondLifeWearable(
                SecondLifeWearableTypes.NewName(type),
                string.Empty,
                type,
                new Dictionary<int, float>(),
                new Dictionary<int, Guid>())
            {
                LegacyBlocks = blocks,
            };
        }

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

            // The permissions and sale blocks sit between the description and the type line. They are kept verbatim
            // so a save writes back what the asset carried (LLPermissions/LLSaleInfo::exportLegacyStream).
            var legacy = new StringBuilder();
            string typeLine;
            while (true)
            {
                var line = ReadPopulatedLine(reader) ?? throw new InvalidDataException("The wearable asset has no 'type' block.");
                if (line.StartsWith("type ", StringComparison.Ordinal))
                {
                    typeLine = line;
                    break;
                }

                legacy.Append(line.TrimEnd('\r')).Append('\n');
            }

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
                textures)
            {
                LegacyBlocks = legacy.ToString(),
            };
        }

        /// <summary>The permissions and sale_info blocks as read, newline-terminated; empty for a new wearable.</summary>
        public string LegacyBlocks { get; init; } = string.Empty;

        /// <summary>
        /// Writes the asset text as LLWearable::exportStream does (llwearable.cpp:96-143): version 22, every visual param
        /// the type owns in id order with terse two-decimal weights (missing ones at their default), then every local
        /// texture slot of the type in slot order (missing ones at the slot default, llviewerwearable.cpp:424-447).
        /// </summary>
        public byte[] Write(SecondLifeAvatarDefinition definition)
        {
            ArgumentNullException.ThrowIfNull(definition);
            var typeName = SecondLifeWearableTypes.Name(Type);
            var ids = new List<int>();
            foreach (var parameter in definition.ParametersById.Values)
            {
                if (parameter.Editor is { } editor && string.Equals(editor.Wearable, typeName, StringComparison.Ordinal))
                {
                    ids.Add(parameter.Id);
                }
            }

            ids.Sort();
            var builder = new StringBuilder(64 + ids.Count * 12);
            builder.Append("LLWearable version ").Append(CurrentDefinitionVersion.ToString(CultureInfo.InvariantCulture)).Append('\n');
            builder.Append(Name).Append('\n');
            builder.Append(Description).Append('\n');
            builder.Append(LegacyBlocks.Length > 0 ? LegacyBlocks : DefaultLegacyBlocks);
            builder.Append("type ").Append(Type.ToString(CultureInfo.InvariantCulture)).Append('\n');
            builder.Append("parameters ").Append(ids.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
            foreach (var id in ids)
            {
                var weight = Parameters.TryGetValue(id, out var value) ? value : definition.ParametersById[id].DefaultWeight;
                builder.Append(id.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(TerseWeight(weight)).Append('\n');
            }

            var slots = SecondLifeWearableTypes.TextureSlots(Type);
            builder.Append("textures ").Append(slots.Length.ToString(CultureInfo.InvariantCulture)).Append('\n');
            foreach (var slot in slots)
            {
                var id = Textures.TryGetValue(slot, out var texture) ? texture : SecondLifeWearableTypes.DefaultTexture(slot);
                builder.Append(slot.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(id.ToString("D")).Append('\n');
            }

            return Encoding.UTF8.GetBytes(builder.ToString());
        }

        /// <summary>terse_F32_to_string (llwearable.cpp:750-778): "%.2f", trailing zeros and point dropped, and a leading zero
        /// dropped ("0.59" to ".59", "-0.59" to "-.59").</summary>
        public static string TerseWeight(float weight)
        {
            var text = weight.ToString("F2", CultureInfo.InvariantCulture);
            var length = text.Length;
            while (length > 0 && text[length - 1] == '0')
            {
                length--;
            }

            text = text[..length];
            if (text.Length > 0 && text[^1] == '.')
            {
                return text[..^1];
            }

            if (text.Length > 1 && text[0] == '-' && text[1] == '0')
            {
                return "-" + text[2..];
            }

            return text.Length > 0 && text[0] == '0' ? text[1..] : text;
        }

        // A default-constructed LLPermissions/LLSaleInfo: all masks zero, null ids, not for sale.
        private const string DefaultLegacyBlocks =
            "\tpermissions 0\n\t{\n\t\tbase_mask\t00000000\n\t\towner_mask\t00000000\n\t\tgroup_mask\t00000000\n"
            + "\t\teveryone_mask\t00000000\n\t\tnext_owner_mask\t00000000\n"
            + "\t\tcreator_id\t00000000-0000-0000-0000-000000000000\n\t\towner_id\t00000000-0000-0000-0000-000000000000\n"
            + "\t\tlast_owner_id\t00000000-0000-0000-0000-000000000000\n\t\tgroup_id\t00000000-0000-0000-0000-000000000000\n"
            + "\t}\n\tsale_info\t0\n\t{\n\t\tsale_type\tnot\n\t\tsale_price\t10\n\t}\n";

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
