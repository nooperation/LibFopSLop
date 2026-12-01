using System.Buffers.Text;
using System.Globalization;
using System.Text;

namespace LibFopSLop.Protocol
{
    public sealed class NotecardFormatException : Exception
    {
        public NotecardFormatException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }

    /// <summary>One item embedded in a notecard's LLEmbeddedItems block.</summary>
    public sealed record NotecardEmbeddedItem(Guid ItemId, Guid ParentId, Guid AssetId, string AssetType,
        string InventoryType, string Name, string Description, uint Flags)
    {
        /// <summary>
        /// The original block from the <c>ext char index</c> line through the item's closing brace. Re-encoding with
        /// this block preserves permissions, sale info, metadata and the asset-id/shadow-id form exactly.
        /// </summary>
        public byte[] Raw { get; init; } = [];
    }

    /// <summary>A notecard's text and its embedded inventory items.</summary>
    public sealed record NotecardContents(string Text, IReadOnlyList<NotecardEmbeddedItem> Items);

    public static class NotecardCodec
    {
        public const int MaximumTextBytes = 65536;
        public const int MaximumAssetBytes = MaximumTextBytes + 1024;
        private const int MaximumItemLineBytes = 16384;
        private const int MaximumEmbeddedItems = 1000;
        private const string Header = "Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\n";
        private static readonly UTF8Encoding s_utf8 = new(false, true);

        public static byte[] Encode(string text)
        {
            return Encode(text, []);
        }

        /// <summary>
        /// Encodes the text and the supplied embedded-item blocks. Unlike <see cref="Decode"/>, this overload writes
        /// each item's original block back, matching LLViewerTextEditor::exportBuffer (llviewertexteditor.cpp:1393-1410)
        /// and LLNotecard::exportStream (llnotecard.cpp:260-286).
        /// </summary>
        public static byte[] Encode(string text, IReadOnlyList<NotecardEmbeddedItem> items)
        {
            ArgumentNullException.ThrowIfNull(text);
            ArgumentNullException.ThrowIfNull(items);
            if (items.Count > MaximumEmbeddedItems)
            {
                throw new ArgumentOutOfRangeException(nameof(items), "A notecard can embed at most 1000 items.");
            }

            if (text.Contains('\0') == true)
            {
                throw new ArgumentException("Notecard text cannot contain null characters.", nameof(text));
            }
            byte[] content;
            try
            {
                ArgumentOutOfRangeException.ThrowIfGreaterThan(s_utf8.GetByteCount(text), MaximumTextBytes, nameof(text));
                content = s_utf8.GetBytes(text);
            }
            catch (EncoderFallbackException)
            {
                throw new ArgumentException("Notecard text must contain valid Unicode.", nameof(text));
            }

            using var output = new MemoryStream();
            var header = items.Count == 0
                ? Header
                : "Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount " +
                    items.Count.ToString(CultureInfo.InvariantCulture) + "\n";
            output.Write(Encoding.ASCII.GetBytes(header));
            if (items.Count > 0)
            {
                foreach (var item in items)
                {
                    if (item.Raw.Length == 0 || item.Raw.Length > MaximumAssetBytes)
                    {
                        throw new ArgumentException("Each embedded item must carry its original Raw block.", nameof(items));
                    }

                    output.Write("{\n"u8);
                    output.Write(item.Raw);
                    output.Write("}\n"u8);
                }

                output.Write("}\n"u8);
            }

            output.Write(Encoding.ASCII.GetBytes("Text length " + content.Length.ToString(CultureInfo.InvariantCulture) + "\n"));
            output.Write(content);
            output.Write("}\n"u8);
            return output.ToArray();
        }

        public static string Decode(ReadOnlySpan<byte> asset)
        {
            var contents = DecodeContents(asset);
            if (contents.Items.Count > 0)
            {
                // The save path re-encodes with count 0, so reading is supported but overwriting is refused
                // until embedded items can be written back faithfully.
                throw new NotecardFormatException("NotecardEmbeddedInventoryUnsupported");
            }

            return contents.Text;
        }

        /// <summary>
        /// Parses the notecard text and its LLEmbeddedItems inventory rows (LLNotecard::importStream and
        /// LLNotecard::importEmbeddedItemsStream, llnotecard.cpp:36-180). Item names/descriptions end at the
        /// viewer's '|' delimiter; nested permission/sale/metadata blocks are skipped.
        /// </summary>
        public static NotecardContents DecodeContents(ReadOnlySpan<byte> asset)
        {
            if (asset.Length > MaximumAssetBytes
                || ReadLine(ref asset).SequenceEqual("Linden text version 2"u8) == false
                || ReadLine(ref asset).SequenceEqual("{"u8) == false
                || ReadLine(ref asset).SequenceEqual("LLEmbeddedItems version 1"u8) == false
                || ReadLine(ref asset).SequenceEqual("{"u8) == false)
            {
                throw new NotecardFormatException("NotecardHeaderUnsupported");
            }

            var countLine = ReadLine(ref asset);
            var countPrefix = "count "u8;
            if (countLine.StartsWith(countPrefix) == false
                || Utf8Parser.TryParse(countLine[countPrefix.Length..], out int count, out var countConsumed) == false
                || countConsumed != countLine.Length - countPrefix.Length
                || count is < 0 or > MaximumEmbeddedItems)
            {
                throw new NotecardFormatException("NotecardHeaderMalformed");
            }

            var items = new List<NotecardEmbeddedItem>(count);
            var embeddedStart = asset;
            for (var index = 0; index < count; index++)
            {
                if (ReadLine(ref asset).SequenceEqual("{"u8) == false)
                {
                    throw new NotecardFormatException("NotecardEmbeddedInventoryMalformed");
                }

                // Keep the exact "ext char index" line and inv_item block so saves can write it back unchanged.
                var rawStart = embeddedStart.Length - asset.Length;
                if (ReadLine(ref asset).StartsWith("ext char index "u8) == false
                    || TrimStart(ReadLine(ref asset)).StartsWith("inv_item"u8) == false
                    || ReadLine(ref asset).SequenceEqual("{"u8) == false)
                {
                    throw new NotecardFormatException("NotecardEmbeddedInventoryMalformed");
                }

                var item = ReadEmbeddedItem(ref asset);
                var rawEnd = embeddedStart.Length - asset.Length;
                items.Add(item with { Raw = embeddedStart[rawStart..rawEnd].ToArray() });
                if (ReadLine(ref asset).SequenceEqual("}"u8) == false)
                {
                    throw new NotecardFormatException("NotecardEmbeddedInventoryMalformed");
                }
            }

            if (ReadLine(ref asset).SequenceEqual("}"u8) == false)
            {
                throw new NotecardFormatException("NotecardHeaderMalformed");
            }

            var lengthLine = ReadLine(ref asset);
            var lengthPrefix = "Text length "u8;
            if (lengthLine.StartsWith(lengthPrefix) == false
                || Utf8Parser.TryParse(lengthLine[lengthPrefix.Length..], out int length, out var consumed) == false
                || consumed != lengthLine.Length - lengthPrefix.Length
                || length < 0
                || length > MaximumTextBytes
                || asset.Length < length)
            {
                throw new NotecardFormatException("NotecardTextLengthInvalid");
            }
            var footer = asset[length..];
            if (footer.SequenceEqual("}\n"u8) == false && footer.SequenceEqual("}\n\0"u8) == false)
            {
                throw new NotecardFormatException("NotecardFooterMalformed");
            }
            var content = asset[..length];
            if (content.Contains((byte)0) == true)
            {
                throw new NotecardFormatException("NotecardTextContainsNull");
            }
            try
            {
                return new NotecardContents(s_utf8.GetString(content), items.AsReadOnly());
            }
            catch (DecoderFallbackException)
            {
                throw new NotecardFormatException("NotecardTextInvalidUtf8");
            }
        }

        private static NotecardEmbeddedItem ReadEmbeddedItem(ref ReadOnlySpan<byte> asset)
        {
            var itemId = Guid.Empty;
            var parentId = Guid.Empty;
            var assetId = Guid.Empty;
            var assetType = string.Empty;
            var inventoryType = string.Empty;
            var name = string.Empty;
            var description = string.Empty;
            var flags = 0u;
            var depth = 0;
            while (true)
            {
                var line = ReadItemLine(ref asset).Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                if (line == "}")
                {
                    if (depth == 0)
                    {
                        break;
                    }

                    depth--;
                    continue;
                }

                if (line == "{")
                {
                    depth++;
                    continue;
                }

                if (depth > 0)
                {
                    continue;
                }

                var separator = line.IndexOfAny([' ', '\t']);
                if (separator <= 0)
                {
                    continue;
                }

                var key = line[..separator];
                var value = line[(separator + 1)..].Trim();
                switch (key)
                {
                    case "item_id" or "obj_id":
                        _ = Guid.TryParse(value, out itemId);
                        break;
                    case "parent_id":
                        _ = Guid.TryParse(value, out parentId);
                        break;
                    case "asset_id":
                        _ = Guid.TryParse(value, out assetId);
                        break;
                    case "type":
                        assetType = value;
                        break;
                    case "inv_type":
                        inventoryType = value;
                        break;
                    case "flags":
                        _ = uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out flags);
                        break;
                    case "name":
                        name = ReadDelimitedText(value, ref asset, multiline: false);
                        break;
                    case "desc":
                        description = ReadDelimitedText(value, ref asset, multiline: true);
                        break;
                }
            }

            return new NotecardEmbeddedItem(itemId, parentId, assetId, assetType, inventoryType, name, description, flags);
        }

        /// <summary>Reads a name/description up to the '|' delimiter, continuing across lines for descriptions.</summary>
        private static string ReadDelimitedText(string first, ref ReadOnlySpan<byte> asset, bool multiline)
        {
            var builder = new StringBuilder();
            var line = first;
            while (true)
            {
                var pipe = line.IndexOf('|');
                if (pipe >= 0)
                {
                    builder.Append(line[..pipe]);
                    return builder.ToString();
                }

                builder.Append(line);
                if (multiline == false)
                {
                    return builder.ToString();
                }

                builder.Append('\n');
                line = ReadItemLine(ref asset).Trim();
            }
        }

        private static ReadOnlySpan<byte> TrimStart(ReadOnlySpan<byte> line)
        {
            var start = 0;
            while (start < line.Length && (line[start] == (byte)' ' || line[start] == (byte)'\t'))
            {
                start++;
            }

            return line[start..];
        }

        private static string ReadItemLine(ref ReadOnlySpan<byte> bytes)
        {
            var end = bytes.IndexOf((byte)'\n');
            if (end < 0 || end > MaximumItemLineBytes)
            {
                throw new NotecardFormatException("NotecardEmbeddedInventoryMalformed");
            }

            var line = bytes[..end];
            bytes = bytes[(end + 1)..];
            if (line.IsEmpty == false && line[^1] == (byte)'\r')
            {
                line = line[..^1];
            }

            return Encoding.UTF8.GetString(line);
        }

        private static ReadOnlySpan<byte> ReadLine(ref ReadOnlySpan<byte> bytes)
        {
            var end = bytes.IndexOf((byte)'\n');
            if (end < 0 || end > 128)
            {
                throw new NotecardFormatException("NotecardHeaderMalformed");
            }
            var line = bytes[..end];
            bytes = bytes[(end + 1)..];
            if (line.IsEmpty == false && line[^1] == '\r')
            {
                return line[..^1];
            }
            return line;
        }
    }
}
