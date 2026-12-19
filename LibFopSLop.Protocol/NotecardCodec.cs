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
    public sealed record NotecardEmbeddedItem(Guid ItemId, Guid ParentId, Guid AssetId, string AssetType, string InventoryType, string Name, string Description, uint Flags)
    {
        /// <summary>
        /// The original block from the <c>ext char index</c> line through the item's closing brace. Re-encoding with
        /// this block preserves permissions, sale info, metadata and the asset-id/shadow-id form exactly.
        /// </summary>
        public byte[] Raw { get; init; } = [];

        /// <summary>The block's <c>ext char index</c>: the text marks the item with <see cref="Character"/>.</summary>
        public int CharIndex { get; init; }

        /// <summary>
        /// The text character standing for this item: LLTextEditor::FIRST_EMBEDDED_CHAR (0x100000, lltexteditor.h:81)
        /// plus <see cref="CharIndex"/>, a surrogate pair in a .NET string.
        /// </summary>
        public string Character => char.ConvertFromUtf32(NotecardCodec.FirstEmbeddedChar + CharIndex);
    }

    /// <summary>A notecard's text and its embedded inventory items.</summary>
    public sealed record NotecardContents(string Text, IReadOnlyList<NotecardEmbeddedItem> Items)
    {
        /// <summary>True when the text was recovered but the embedded-item block could not be decoded.</summary>
        public bool EmbeddedItemsUnparsed { get; init; }
    }

    public static class NotecardCodec
    {
        public const int MaximumTextBytes = 65536;

        /// <summary>LLTextEditor::FIRST_EMBEDDED_CHAR (lltexteditor.h:81): embedded item n is the code point 0x100000 + n.</summary>
        public const int FirstEmbeddedChar = 0x100000;

        /// <summary>LLTextEditor::LAST_EMBEDDED_CHAR (lltexteditor.h:82).</summary>
        public const int LastEmbeddedChar = 0x10FFFF;

        /// <summary>
        /// The text is capped at 64 KiB, but a notecard may also embed up to 1000 inventory-item
        /// blocks. A small fixed overhead rejected otherwise readable notecards with embedded
        /// inventory, so allow a reasonable block allowance on top of the text limit.
        /// </summary>
        public const int MaximumAssetBytes = MaximumTextBytes + (1024 * 1024);
        private const int MaximumItemLineBytes = 16384;
        private const int MaximumEmbeddedItems = 1000;
        private const string Header = "Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\n";
        private static readonly UTF8Encoding s_utf8 = new(false, true);

        public static byte[] Encode(string text)
        {
            return Encode(text, []);
        }

        /// <summary>
        /// Builds one embedded item the way the viewer writes an inventory item dropped into a notecard:
        /// LLNotecard::exportEmbeddedItemsStream's <c>ext char index</c> line followed by
        /// LLInventoryItem::exportLegacyStream (llnotecard.cpp:200-230, llinventory.cpp). <paramref name="assetType"/> and
        /// <paramref name="inventoryType"/> are the legacy names ("landmark", "notecard", "texture", …). Insert
        /// <see cref="NotecardEmbeddedItem.Character"/> into the text where the item should appear, and pass the item to
        /// <see cref="Encode(string, IReadOnlyList{NotecardEmbeddedItem})"/>.
        /// </summary>
        public static NotecardEmbeddedItem CreateEmbeddedItem(
            int charIndex,
            Guid itemId,
            Guid parentId,
            Guid assetId,
            string assetType,
            string inventoryType,
            string name,
            string description,
            Guid creatorId,
            Guid ownerId,
            uint baseMask,
            uint ownerMask,
            uint nextOwnerMask,
            uint flags = 0,
            long creationDate = 0)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(charIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(charIndex, LastEmbeddedChar - FirstEmbeddedChar);
            ArgumentException.ThrowIfNullOrWhiteSpace(assetType);
            ArgumentException.ThrowIfNullOrWhiteSpace(inventoryType);
            ArgumentNullException.ThrowIfNull(name);
            ArgumentNullException.ThrowIfNull(description);
            var safeName = name.Replace("|", " ", StringComparison.Ordinal).Replace('\n', ' ');
            var safeDescription = description.Replace("|", " ", StringComparison.Ordinal).Replace('\n', ' ');
            var text = new StringBuilder(640);
            text.Append(CultureInfo.InvariantCulture, $"ext char index {charIndex}\n");
            text.Append("inv_item\t0\n{\n");
            text.Append(CultureInfo.InvariantCulture, $"\titem_id\t{itemId:D}\n");
            text.Append(CultureInfo.InvariantCulture, $"\tparent_id\t{parentId:D}\n");
            text.Append("\tpermissions 0\n\t{\n");
            text.Append(CultureInfo.InvariantCulture, $"\t\tbase_mask\t{baseMask:x8}\n");
            text.Append(CultureInfo.InvariantCulture, $"\t\towner_mask\t{ownerMask:x8}\n");
            text.Append("\t\tgroup_mask\t00000000\n");
            text.Append("\t\teveryone_mask\t00000000\n");
            text.Append(CultureInfo.InvariantCulture, $"\t\tnext_owner_mask\t{nextOwnerMask:x8}\n");
            text.Append(CultureInfo.InvariantCulture, $"\t\tcreator_id\t{creatorId:D}\n");
            text.Append(CultureInfo.InvariantCulture, $"\t\towner_id\t{ownerId:D}\n");
            text.Append(CultureInfo.InvariantCulture, $"\t\tlast_owner_id\t{ownerId:D}\n");
            text.Append("\t\tgroup_id\t00000000-0000-0000-0000-000000000000\n");
            text.Append("\t}\n");
            text.Append(CultureInfo.InvariantCulture, $"\tasset_id\t{assetId:D}\n");
            text.Append(CultureInfo.InvariantCulture, $"\ttype\t{assetType}\n");
            text.Append(CultureInfo.InvariantCulture, $"\tinv_type\t{inventoryType}\n");
            text.Append(CultureInfo.InvariantCulture, $"\tflags\t{flags:x8}\n");
            text.Append("\tsale_info\t0\n\t{\n\t\tsale_type\tnot\n\t\tsale_price\t0\n\t}\n");
            text.Append(CultureInfo.InvariantCulture, $"\tname\t{safeName}|\n");
            text.Append(CultureInfo.InvariantCulture, $"\tdesc\t{safeDescription}|\n");
            text.Append(CultureInfo.InvariantCulture, $"\tcreation_date\t{creationDate}\n");
            text.Append("}\n");
            return new NotecardEmbeddedItem(itemId, parentId, assetId, assetType, inventoryType, safeName, safeDescription, flags)
            {
                Raw = Encoding.UTF8.GetBytes(text.ToString()),
                CharIndex = charIndex,
            };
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
            try
            {
                return DecodeContentsStrict(asset);
            }
            catch (NotecardFormatException)
            {
                // Some older or third-party notecards have a valid text payload but an embedded-item
                // block that the strict viewer-compatible parser rejects. Reading the text is still
                // safe; saving is disabled when the embedded inventory could not be preserved.
                if (TryDecodeFallbackText(asset, out var text))
                {
                    return new NotecardContents(text, []) { EmbeddedItemsUnparsed = true };
                }

                throw;
            }
        }

        private static NotecardContents DecodeContentsStrict(ReadOnlySpan<byte> asset)
        {
            if (asset.Length > MaximumAssetBytes)
            {
                throw new NotecardFormatException("NotecardHeaderUnsupported");
            }

            var versionLine = ReadLine(ref asset);
            if ((versionLine.SequenceEqual("Linden text version 1"u8) == false
                    && versionLine.SequenceEqual("Linden text version 2"u8) == false)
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
                var extCharLine = TrimStart(ReadLine(ref asset));
                if ((extCharLine.StartsWith("ext char index "u8) == false
                        && extCharLine.StartsWith("ext char index\t"u8) == false)
                    || TrimStart(ReadLine(ref asset)).StartsWith("inv_item"u8) == false
                    || TrimStart(ReadLine(ref asset)).SequenceEqual("{"u8) == false)
                {
                    throw new NotecardFormatException("NotecardEmbeddedInventoryMalformed");
                }

                var item = ReadEmbeddedItem(ref asset);
                var rawEnd = embeddedStart.Length - asset.Length;
                var charIndexText = extCharLine["ext char index"u8.Length..];
                _ = Utf8Parser.TryParse(TrimStart(charIndexText), out int charIndex, out _);
                items.Add(item with { Raw = embeddedStart[rawStart..rawEnd].ToArray(), CharIndex = Math.Max(0, charIndex) });
                if (TrimStart(ReadLine(ref asset)).SequenceEqual("}"u8) == false)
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

        /// <summary>
        /// Finds the Text length line and returns its exact UTF-8 payload without requiring the embedded-item
        /// block or footer to parse. This is a read-only recovery path for older/third-party notecards.
        /// </summary>
        private static bool TryDecodeFallbackText(ReadOnlySpan<byte> asset, out string text)
        {
            text = string.Empty;
            if (asset.StartsWith("﻿"u8))
            {
                asset = asset[3..];
            }

            var position = 0;
            var firstLine = true;
            var textLength = -1;
            var textStart = -1;
            var looseLength = -1;
            var looseStart = -1;
            while (position < asset.Length)
            {
                var relativeEnd = asset[position..].IndexOf((byte)'\n');
                if (relativeEnd < 0)
                {
                    break;
                }

                var lineEnd = position + relativeEnd;
                var line = asset[position..lineEnd];
                if (line.Length > 0 && line[^1] == (byte)'\r')
                {
                    line = line[..^1];
                }

                var trimmed = TrimStart(line);
                if (firstLine)
                {
                    firstLine = false;
                    if (trimmed.StartsWith("Linden text version "u8) == false)
                    {
                        return false;
                    }
                }

                var prefix = "Text length "u8;
                if (trimmed.StartsWith(prefix)
                    && Utf8Parser.TryParse(trimmed[prefix.Length..], out int length, out var consumed)
                    && consumed == trimmed.Length - prefix.Length
                    && length is >= 0 and <= MaximumTextBytes)
                {
                    var candidateStart = lineEnd + 1;
                    if (asset.Length - candidateStart >= length)
                    {
                        if (looseStart < 0)
                        {
                            looseLength = length;
                            looseStart = candidateStart;
                        }

                        // A real Text length line is followed by its exact payload and then the
                        // notecard footer. Requiring that shape prevents a line inside the body
                        // (or inside an embedded item's description) from hijacking recovery.
                        if (IsNotecardFooter(asset[(candidateStart + length)..]))
                        {
                            textLength = length;
                            textStart = candidateStart;
                            break;
                        }
                    }
                }

                position = lineEnd + 1;
            }

            if (textLength < 0 && looseStart >= 0)
            {
                textLength = looseLength;
                textStart = looseStart;
            }

            if (textLength < 0 || textStart < 0 || asset.Length - textStart < textLength)
            {
                return false;
            }

            var content = asset.Slice(textStart, textLength);
            if (content.Contains((byte)0))
            {
                return false;
            }

            try
            {
                text = s_utf8.GetString(content);
                return true;
            }
            catch (DecoderFallbackException)
            {
                return false;
            }
        }

        /// <summary>
        /// True when the bytes after a candidate text payload are only the notecard's closing brace,
        /// trailing whitespace, or null padding. The asset may also end immediately after the text.
        /// </summary>
        private static bool IsNotecardFooter(ReadOnlySpan<byte> footer)
        {
            var index = 0;
            while (index < footer.Length && IsFooterPadding(footer[index]))
            {
                index++;
            }

            if (index == footer.Length)
            {
                return true;
            }

            if (footer[index] != (byte)'}')
            {
                return false;
            }

            for (index++; index < footer.Length; index++)
            {
                if (footer[index] != (byte)'}' && IsFooterPadding(footer[index]) == false)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsFooterPadding(byte value)
        {
            return value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or 0;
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
                    case "shadow_id":
                        assetId = DecodeShadowId(value);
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

        /// <summary>LLInventoryItem's MAGIC_ID (llinventory.cpp:77), the XOR key of a <c>shadow_id</c>.</summary>
        private static readonly Guid ShadowMagic = new("3c115e51-04f4-523c-9fa6-98aff1034730");

        /// <summary>
        /// A <c>shadow_id</c> is the asset id XORed byte-wise with MAGIC_ID in LLUUID byte order (llinventory.cpp:759-764).
        /// </summary>
        private static Guid DecodeShadowId(string value)
        {
            if (Guid.TryParse(value, out var shadow) == false)
            {
                return Guid.Empty;
            }

            Span<byte> bytes = stackalloc byte[16];
            Span<byte> magic = stackalloc byte[16];
            _ = shadow.TryWriteBytes(bytes, bigEndian: true, out _);
            _ = ShadowMagic.TryWriteBytes(magic, bigEndian: true, out _);
            for (var index = 0; index < 16; index++)
            {
                bytes[index] ^= magic[index];
            }

            return new Guid(bytes, bigEndian: true);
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
