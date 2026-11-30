using System.Globalization;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>
    /// Parses the legacy task-inventory text stream downloaded by xfer when RequestTaskInventory is not granted.
    /// The format is the viewer's LLInventoryObject/LLInventoryItem legacy stream: inv_object and inv_item blocks
    /// with nested permissions and sale_info blocks (llinventory.cpp:224-333,694-945).
    /// </summary>
    internal static class LegacyTaskInventory
    {
        private const uint Move = 1u << 19;
        private const uint Copy = 1u << 15;
        private const uint Transfer = 1u << 13;
        private const uint AllPermissions = 0x7FFFFFFF;

        internal static ObjectInventorySnapshot Parse(string text, Guid objectId, short serial)
        {
            ArgumentNullException.ThrowIfNull(text);
            var parser = new Parser(text);
            var items = new List<ObjectInventoryItem>();
            var seen = new HashSet<Guid>();
            while (parser.TryReadNonEmptyLine(out var line) == true)
            {
                parser.SplitKeyword(line, out var keyword, out _);
                switch (keyword)
                {
                    case "inv_item":
                        var item = parser.ParseItem(objectId);
                        if (seen.Add(item.Details.Item.Id) == true)
                        {
                            items.Add(item);
                        }

                        break;
                    case "inv_object":
                        parser.SkipBlock();
                        break;
                    default:
                        parser.SkipUnknown(line);
                        break;
                }
            }

            if (items.Count == 0 && parser.SawContent == true)
            {
                // A file with structure but no items is legal (an empty Contents folder); return it as-is.
            }

            return new ObjectInventorySnapshot(objectId, serial, items.AsReadOnly());
        }

        private sealed class Parser(string text)
        {
            private readonly string[] _lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
            private int _index;

            public bool SawContent { get; private set; }

            public bool TryReadLine(out string line)
            {
                while (_index < _lines.Length)
                {
                    line = _lines[_index++];
                    return true;
                }

                line = string.Empty;
                return false;
            }

            public bool TryReadNonEmptyLine(out string line)
            {
                while (TryReadLine(out line) == true)
                {
                    if (string.IsNullOrWhiteSpace(line) == false)
                    {
                        return true;
                    }
                }

                return false;
            }

            public void SplitKeyword(string line, out string keyword, out string value)
            {
                var start = 0;
                while (start < line.Length && char.IsWhiteSpace(line[start]) == true)
                {
                    start++;
                }

                var end = start;
                while (end < line.Length && char.IsWhiteSpace(line[end]) == false)
                {
                    end++;
                }

                keyword = line[start..end];
                while (end < line.Length && char.IsWhiteSpace(line[end]) == true)
                {
                    end++;
                }

                value = line[end..];
            }

            public void SkipUnknown(string line)
            {
                SawContent = true;
                if (line.Trim() == "{")
                {
                    SkipBlockContents();
                }
            }

            public void SkipBlock()
            {
                SawContent = true;
                RequireBlockStart();
                SkipBlockContents();
            }

            public ObjectInventoryItem ParseItem(Guid objectId)
            {
                SawContent = true;
                RequireBlockStart();
                var raw = new RawItem();
                var hasCreatorMask = false;
                var legacyNextMask = (uint?)null;
                while (TryReadNonEmptyLine(out var line) == true)
                {
                    var trimmed = line.Trim();
                    if (trimmed == "}")
                    {
                        break;
                    }

                    if (trimmed == "{")
                    {
                        continue;
                    }

                    SplitKeyword(line, out var keyword, out var value);
                    switch (keyword)
                    {
                        case "item_id":
                            raw.ItemId = ParseGuid(value);
                            break;
                        case "parent_id":
                            raw.ParentId = ParseGuid(value);
                            break;
                        case "permissions":
                            ParsePermissions(raw, ref hasCreatorMask);
                            break;
                        case "sale_info":
                            ParseSaleInfo(raw, ref legacyNextMask);
                            break;
                        case "asset_id":
                            raw.AssetId = ParseGuid(value);
                            break;
                        case "shadow_id":
                            raw.ShadowId = ParseGuid(value);
                            break;
                        case "type":
                            raw.AssetTypeName = value.Trim();
                            break;
                        case "inv_type":
                            raw.InventoryTypeName = value.Trim();
                            break;
                        case "flags":
                            raw.Flags = ParseHex(value);
                            break;
                        case "name":
                            raw.Name = CleanName(TakeUntilPipe(value));
                            break;
                        case "desc":
                            raw.Description = Unescape(ReadDescription(value));
                            break;
                        case "creation_date":
                            raw.CreationDate = ParseInt(value);
                            break;
                        case "metadata":
                            // Thumbnail/favorite/script runtime metadata is not part of the headless inventory model.
                            break;
                    }
                }

                if (hasCreatorMask == true)
                {
                    raw.BaseMask |= Move;
                    if ((raw.BaseMask & Copy) == 0)
                    {
                        raw.BaseMask |= Transfer;
                    }
                    if (raw.NextOwnerMask != 0)
                    {
                        raw.NextOwnerMask |= Move;
                    }
                }
                if (legacyNextMask is { } legacy)
                {
                    if (legacy == 0)
                    {
                        legacy = raw.OwnerMask;
                    }
                    if ((legacy & Copy) == 0)
                    {
                        legacy |= Transfer;
                    }
                    raw.NextOwnerMask = legacy;
                }

                return raw.ToItem(objectId);
            }

            private void ParsePermissions(RawItem raw, ref bool hasCreatorMask)
            {
                RequireBlockStart();
                while (TryReadNonEmptyLine(out var line) == true)
                {
                    var trimmed = line.Trim();
                    if (trimmed == "}")
                    {
                        return;
                    }

                    if (trimmed == "{")
                    {
                        continue;
                    }

                    SplitKeyword(line, out var keyword, out var value);
                    switch (keyword)
                    {
                        case "creator_mask":
                            raw.BaseMask = ParseHex(value);
                            hasCreatorMask = true;
                            break;
                        case "base_mask":
                            raw.BaseMask = ParseHex(value);
                            break;
                        case "owner_mask":
                            raw.OwnerMask = ParseHex(value);
                            break;
                        case "group_mask":
                            raw.GroupMask = ParseHex(value);
                            break;
                        case "everyone_mask":
                            raw.EveryoneMask = ParseHex(value);
                            break;
                        case "next_owner_mask":
                            raw.NextOwnerMask = ParseHex(value);
                            break;
                        case "creator_id":
                            raw.CreatorId = ParseGuid(value);
                            break;
                        case "owner_id":
                            raw.OwnerId = ParseGuid(value);
                            break;
                        case "last_owner_id":
                            raw.LastOwnerId = ParseGuid(value);
                            break;
                        case "group_id":
                            raw.GroupId = ParseGuid(value);
                            break;
                    }
                }

                throw new FormatException("Unterminated permissions block.");
            }

            private void ParseSaleInfo(RawItem raw, ref uint? legacyNextMask)
            {
                RequireBlockStart();
                while (TryReadNonEmptyLine(out var line) == true)
                {
                    var trimmed = line.Trim();
                    if (trimmed == "}")
                    {
                        return;
                    }

                    if (trimmed == "{")
                    {
                        continue;
                    }

                    SplitKeyword(line, out var keyword, out var value);
                    switch (keyword)
                    {
                        case "sale_type":
                            raw.SaleType = value.Trim() switch
                            {
                                "orig" => "orig",
                                "copy" => "copy",
                                "cntn" => "cntn",
                                _ => "not",
                            };
                            break;
                        case "sale_price":
                            raw.SalePrice = Math.Max(0, ParseInt(value));
                            break;
                        case "perm_mask":
                            legacyNextMask = ParseHex(value);
                            break;
                    }
                }

                throw new FormatException("Unterminated sale_info block.");
            }

            private string ReadDescription(string first)
            {
                // The viewer keeps reading lines until it sees the '|' terminator; unescaped newlines can appear
                // despite the exporter escaping them (llinventory.cpp:859-918).
                if (first.Contains('|') == true)
                {
                    return TakeUntilPipe(first);
                }

                var text = new System.Text.StringBuilder(first);
                while (TryReadLine(out var line) == true)
                {
                    var pipe = line.IndexOf('|');
                    if (pipe >= 0)
                    {
                        text.Append('\n').Append(line.AsSpan(0, pipe));
                        return text.ToString();
                    }

                    text.Append('\n').Append(line);
                }

                return text.ToString();
            }

            private static string TakeUntilPipe(string value)
            {
                var pipe = value.IndexOf('|');
                return pipe < 0 ? value : value[..pipe];
            }

            private static string CleanName(string name)
            {
                var builder = new System.Text.StringBuilder(name.Length);
                foreach (var character in name)
                {
                    builder.Append(char.IsControl(character) == true || character > 0x7E ? ' ' : character == '|' ? ' ' : character);
                }

                return builder.ToString().Trim();
            }

            private static string Unescape(string text)
            {
                // LLStringUtil unescape_string only expands \\ and \n (llstreamtools.cpp:331-350).
                var builder = new System.Text.StringBuilder(text.Length);
                for (var index = 0; index < text.Length; index++)
                {
                    if (text[index] == '\\' && index + 1 < text.Length)
                    {
                        if (text[index + 1] == '\\')
                        {
                            builder.Append('\\');
                            index++;
                            continue;
                        }
                        if (text[index + 1] == 'n')
                        {
                            builder.Append('\n');
                            index++;
                            continue;
                        }
                    }

                    builder.Append(text[index]);
                }

                return builder.ToString();
            }

            private void RequireBlockStart()
            {
                if (TryReadNonEmptyLine(out var line) == false || line.Trim() != "{")
                {
                    throw new FormatException("Expected an inventory block.");
                }
            }

            private void SkipBlockContents()
            {
                var depth = 1;
                while (TryReadLine(out var line) == true)
                {
                    var trimmed = line.Trim();
                    if (trimmed == "{")
                    {
                        depth++;
                    }
                    else if (trimmed == "}")
                    {
                        depth--;
                        if (depth == 0)
                        {
                            return;
                        }
                    }
                }

                throw new FormatException("Unterminated inventory block.");
            }

            private static Guid ParseGuid(string value)
            {
                return Guid.TryParseExact(value.Trim(), "D", out var id) ? id : throw new FormatException("Invalid inventory UUID.");
            }

            private static uint ParseHex(string value)
            {
                return uint.TryParse(value.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : throw new FormatException("Invalid inventory mask or flags.");
            }

            private static int ParseInt(string value)
            {
                return int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : throw new FormatException("Invalid inventory integer.");
            }
        }

        private sealed class RawItem
        {
            public Guid ItemId;
            public Guid ParentId;
            public Guid CreatorId;
            public Guid OwnerId;
            public Guid LastOwnerId;
            public Guid GroupId;
            public Guid AssetId;
            public Guid ShadowId;
            public uint BaseMask;
            public uint OwnerMask;
            public uint GroupMask;
            public uint EveryoneMask;
            public uint NextOwnerMask;
            public uint Flags;
            public string AssetTypeName = string.Empty;
            public string InventoryTypeName = string.Empty;
            public string SaleType = "not";
            public int SalePrice;
            public int CreationDate;
            public string Name = string.Empty;
            public string Description = string.Empty;

            public ObjectInventoryItem ToItem(Guid objectId)
            {
                if (ItemId == Guid.Empty || ParentId != objectId || AssetTypeName.Length == 0)
                {
                    throw new FormatException("Invalid task-inventory row.");
                }

                var permissions = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["creator_id"] = new LlsdXml.Scalar<Guid>(CreatorId),
                    ["owner_id"] = new LlsdXml.Scalar<Guid>(OwnerId),
                    ["last_owner_id"] = new LlsdXml.Scalar<Guid>(LastOwnerId),
                    ["group_id"] = new LlsdXml.Scalar<Guid>(GroupId),
                    ["base_mask"] = new LlsdXml.Scalar<uint>(BaseMask),
                    ["owner_mask"] = new LlsdXml.Scalar<uint>(OwnerMask),
                    ["group_mask"] = new LlsdXml.Scalar<uint>(GroupMask),
                    ["everyone_mask"] = new LlsdXml.Scalar<uint>(EveryoneMask),
                    ["next_owner_mask"] = new LlsdXml.Scalar<uint>(NextOwnerMask),
                });
                var fields = new Dictionary<string, LlsdXml.Value>
                {
                    ["item_id"] = new LlsdXml.Scalar<Guid>(ItemId),
                    ["parent_id"] = new LlsdXml.Scalar<Guid>(ParentId),
                    ["name"] = new LlsdXml.Scalar<string>(Name),
                    ["desc"] = new LlsdXml.Scalar<string>(Description),
                    ["type"] = new LlsdXml.Scalar<string>(AssetTypeName),
                    ["flags"] = new LlsdXml.Scalar<uint>(Flags),
                    ["permissions"] = permissions,
                    ["sale_info"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                    {
                        ["sale_type"] = new LlsdXml.Scalar<string>(SaleType),
                        ["sale_price"] = new LlsdXml.Scalar<int>(SalePrice),
                    }),
                    ["created_at"] = new LlsdXml.Scalar<int>(CreationDate),
                };
                if (InventoryTypeName.Length > 0)
                {
                    fields["inv_type"] = new LlsdXml.Scalar<string>(InventoryTypeName);
                }
                if (AssetId != Guid.Empty)
                {
                    fields["asset_id"] = new LlsdXml.Scalar<Guid>(AssetId);
                }
                else if (ShadowId != Guid.Empty)
                {
                    fields["shadow_id"] = new LlsdXml.Scalar<Guid>(ShadowId);
                }

                var map = new LlsdXml.Map(fields);
                InventoryItem item;
                try
                {
                    item = InventoryAis.ReadItem(map);
                }
                catch (GridException)
                {
                    throw new FormatException("Invalid task-inventory item types.");
                }

                if (item.InventoryType is 2 or 3)
                {
                    // Calling cards and landmarks cannot restrict permissions; LLPermissions::initMasks(type)
                    // resets all five masks to PERM_ALL (llpermissions.cpp:82-88; llinventorytype.cpp:208-218).
                    fields["permissions"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                    {
                        ["creator_id"] = new LlsdXml.Scalar<Guid>(CreatorId),
                        ["owner_id"] = new LlsdXml.Scalar<Guid>(OwnerId),
                        ["last_owner_id"] = new LlsdXml.Scalar<Guid>(LastOwnerId),
                        ["group_id"] = new LlsdXml.Scalar<Guid>(GroupId),
                        ["base_mask"] = new LlsdXml.Scalar<uint>(AllPermissions),
                        ["owner_mask"] = new LlsdXml.Scalar<uint>(AllPermissions),
                        ["group_mask"] = new LlsdXml.Scalar<uint>(AllPermissions),
                        ["everyone_mask"] = new LlsdXml.Scalar<uint>(AllPermissions),
                        ["next_owner_mask"] = new LlsdXml.Scalar<uint>(AllPermissions),
                    });
                    map = new LlsdXml.Map(fields);
                }

                return new ObjectInventoryItem(InventoryAis.ReadDetails(item, map), null, null, null);
            }
        }
    }
}
