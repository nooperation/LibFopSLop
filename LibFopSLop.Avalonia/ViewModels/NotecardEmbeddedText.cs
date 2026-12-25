using System.Text;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What opening an embedded item does (LLViewerTextEditor::openEmbeddedItem, llviewertexteditor.cpp:1154-1192).</summary>
    public enum NotecardEmbeddedOpen
    {
        /// <summary>An asset type openEmbeddedItem does not handle.</summary>
        None,

        /// <summary>openEmbeddedTexture: a texture preview of the asset.</summary>
        Texture,

        /// <summary>openEmbeddedSound: play it locally as a UI sound, then the copy dialog.</summary>
        Sound,

        /// <summary>openEmbeddedLandmark: the landmark's place profile.</summary>
        Landmark,

        /// <summary>openEmbeddedCallingcard: the profile in the description, else the creator's.</summary>
        CallingCard,

        /// <summary>showCopyToInvDialog (ConfirmItemCopy) for notecards, scripts, wearables, objects, animations, gestures and settings.</summary>
        CopyDialog,

        /// <summary>openEmbeddedGLTFMaterial: the material editor upstream; here the copy dialog.</summary>
        Material,
    }

    /// <summary>One item embedded in the open notecard, listed under its text.</summary>
    public sealed record NotecardEmbeddedRow(NotecardEmbeddedItem Item, string TypeLabel, string Token)
    {
        public string Name => Item.Name;

        /// <summary>The LLAssetType number of the item (texture 0, landmark 3, notecard 7, …), or -1 when unknown.</summary>
        public int AssetTypeCode => NotecardEmbeddedText.AssetTypeCode(Item.AssetType);

        public NotecardEmbeddedOpen OpenAction => NotecardEmbeddedText.OpenActionFor(Item.AssetType);

        public override string ToString() => $"{TypeLabel}: {Item.Name}";
    }

    /// <summary>
    /// The official editor draws each embedded item inline as an icon and its name (LLEmbeddedItems,
    /// llviewertexteditor.cpp:540-620); in the text it is the code point 0x100000 + its ext char index. A plain text box
    /// shows that code point as an unreadable glyph, so the editor shows a readable token instead (⟦Landmark: Name⟧),
    /// and turns each intact token back into its character on save. Deleting or breaking a token removes the item from
    /// the text, as deleting the inline item does upstream.
    /// </summary>
    public static class NotecardEmbeddedText
    {
        public const char TokenOpen = '\u27E6';
        public const char TokenClose = '\u27E7';

        public static IReadOnlyList<NotecardEmbeddedRow> Rows(IReadOnlyList<NotecardEmbeddedItem> items)
        {
            ArgumentNullException.ThrowIfNull(items);
            var rows = new NotecardEmbeddedRow[items.Count];
            for (var index = 0; index < items.Count; index++)
            {
                var label = TypeLabel(items[index].AssetType);
                rows[index] = new NotecardEmbeddedRow(items[index], label, $"{TokenOpen}{label}: {items[index].Name}{TokenClose}");
            }

            return rows;
        }

        /// <summary>The text with every embedded character replaced by its item's token.</summary>
        public static string ToDisplay(string text, IReadOnlyList<NotecardEmbeddedRow> rows)
        {
            ArgumentNullException.ThrowIfNull(text);
            ArgumentNullException.ThrowIfNull(rows);
            if (rows.Count == 0)
            {
                return text;
            }

            var builder = new StringBuilder(text.Length + rows.Count * 24);
            foreach (var rune in text.EnumerateRunes())
            {
                if (rune.Value >= NotecardCodec.FirstEmbeddedChar && FindRow(rows, rune.Value - NotecardCodec.FirstEmbeddedChar) is { } row)
                {
                    builder.Append(row.Token);
                }
                else
                {
                    // An embedded character with no item stays as it is (upstream shows LL_UNKNOWN_CHAR for it).
                    builder.Append(rune.ToString());
                }
            }

            return builder.ToString();
        }

        /// <summary>The text with every intact token turned back into its embedded character.</summary>
        public static string ToStored(string display, IReadOnlyList<NotecardEmbeddedRow> rows)
        {
            ArgumentNullException.ThrowIfNull(display);
            ArgumentNullException.ThrowIfNull(rows);
            if (rows.Count == 0 || display.Contains(TokenOpen) == false)
            {
                return display;
            }

            var builder = new StringBuilder(display.Length);
            var position = 0;
            while (position < display.Length)
            {
                var open = display.IndexOf(TokenOpen, position);
                if (open < 0)
                {
                    builder.Append(display, position, display.Length - position);
                    break;
                }

                builder.Append(display, position, open - position);
                var matched = false;
                foreach (var row in rows)
                {
                    if (string.CompareOrdinal(display, open, row.Token, 0, row.Token.Length) == 0)
                    {
                        builder.Append(row.Item.Character);
                        position = open + row.Token.Length;
                        matched = true;
                        break;
                    }
                }

                if (matched == false)
                {
                    builder.Append(TokenOpen);
                    position = open + 1;
                }
            }

            return builder.ToString();
        }

        /// <summary>Where the intact tokens are. A replacement inside one would take its item out of the notecard.</summary>
        public static IReadOnlyList<(int Start, int End)> TokenRanges(string display, IReadOnlyList<NotecardEmbeddedRow> rows)
        {
            var ranges = new List<(int Start, int End)>();
            foreach (var token in rows.Select(static row => row.Token).Distinct())
            {
                for (var at = display.IndexOf(token, StringComparison.Ordinal); at >= 0; at = display.IndexOf(token, at + token.Length, StringComparison.Ordinal))
                {
                    ranges.Add((at, at + token.Length));
                }
            }

            return ranges;
        }

        /// <summary>Readable names for LLAssetType's legacy type strings (llassettype.cpp).</summary>
        public static string TypeLabel(string assetType) => assetType switch
        {
            "texture" or "txtr_tga" or "jpeg" => "Texture",
            "sound" or "snd_wav" => "Sound",
            "callcard" => "Calling card",
            "landmark" => "Landmark",
            "clothing" => "Clothing",
            "object" => "Object",
            "notecard" => "Notecard",
            "lsltext" or "lslbyte" => "Script",
            "bodypart" => "Body part",
            "animatn" => "Animation",
            "gesture" => "Gesture",
            "mesh" => "Mesh",
            "settings" => "Settings",
            "material" => "Material",
            _ => "Item",
        };

        /// <summary>The LLAssetType number for a legacy type string; the same number is the default folder's preferred type.</summary>
        public static int AssetTypeCode(string assetType) => assetType switch
        {
            "texture" => 0,
            "sound" => 1,
            "callcard" => 2,
            "landmark" => 3,
            "clothing" => 5,
            "object" => 6,
            "notecard" => 7,
            "lsltext" => 10,
            "bodypart" => 13,
            "animatn" => 20,
            "gesture" => 21,
            "mesh" => 49,
            "settings" => 56,
            "material" => 57,
            _ => -1,
        };

        public static NotecardEmbeddedOpen OpenActionFor(string assetType) => assetType switch
        {
            "texture" => NotecardEmbeddedOpen.Texture,
            "sound" => NotecardEmbeddedOpen.Sound,
            "landmark" => NotecardEmbeddedOpen.Landmark,
            "callcard" => NotecardEmbeddedOpen.CallingCard,
            "material" => NotecardEmbeddedOpen.Material,
            "notecard" or "lsltext" or "clothing" or "object" or "bodypart" or "animatn" or "gesture" or "settings" => NotecardEmbeddedOpen.CopyDialog,
            _ => NotecardEmbeddedOpen.None,
        };

        /// <summary>
        /// openEmbeddedCallingcard (llviewertexteditor.cpp:1246-1256): a calling card names its resident in the description;
        /// without one it opens the creator's profile, read from the item's permissions block.
        /// </summary>
        public static Guid CallingCardProfileId(NotecardEmbeddedItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (Guid.TryParse(item.Description.Trim(), out var described))
            {
                return described;
            }

            var raw = Encoding.UTF8.GetString(item.Raw);
            var key = raw.IndexOf("creator_id", StringComparison.Ordinal);
            if (key < 0)
            {
                return Guid.Empty;
            }

            var start = key + "creator_id".Length;
            while (start < raw.Length && (raw[start] == '\t' || raw[start] == ' '))
            {
                start++;
            }

            return start + 36 <= raw.Length && Guid.TryParse(raw.AsSpan(start, 36), out var creator) ? creator : Guid.Empty;
        }

        private static NotecardEmbeddedRow? FindRow(IReadOnlyList<NotecardEmbeddedRow> rows, int charIndex)
        {
            foreach (var row in rows)
            {
                if (row.Item.CharIndex == charIndex)
                {
                    return row;
                }
            }

            return null;
        }
    }
}
