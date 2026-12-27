using System.Globalization;
using System.Text;

namespace LibFopSLop.Client
{
    /// <summary>
    /// Names and descriptions of inventory items and objects. The grid drops every character outside printable ASCII without
    /// a word ("café" is kept as "caf", in the world as "caf??"), and the official viewer does not let anyone type one (<c>validateASCIIPrintableNoPipe</c>,
    /// llfolderview.cpp:224). Here letters with accents become the plain letter, and what has no plain form is refused.
    /// </summary>
    public static class InventoryNames
    {
        /// <summary>DB_INV_ITEM_NAME_STR_LEN.</summary>
        public const int MaximumNameLength = 63;

        /// <summary>DB_INV_ITEM_DESC_STR_LEN.</summary>
        public const int MaximumDescriptionLength = 127;

        /// <summary>The text with accents, typographic quotes and dashes in their plain form. Other characters stay.</summary>
        public static string Plain(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            if (text.All(char.IsAscii))
            {
                return text;
            }

            var plain = new StringBuilder(text.Length);
            foreach (var rune in text.EnumerateRunes())
            {
                if (rune.IsAscii)
                {
                    plain.Append((char)rune.Value);
                }
                else if (Known(rune.Value) is { } known)
                {
                    plain.Append(known);
                }
                else
                {
                    AppendWithoutAccent(plain, rune);
                }
            }

            return plain.ToString();
        }

        /// <summary>Why the grid would not keep this name as it is, in plain words, or null.</summary>
        public static string? Problem(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "A name is needed.";
            }

            return ProblemOf(name, "name") ?? (name.Length > MaximumNameLength ? $"A name can have {MaximumNameLength} characters at most." : null);
        }

        internal static string Usable(string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            var plain = Plain(name);
            return Problem(plain) is { } problem ? throw new ArgumentException(problem) : plain;
        }

        internal static string UsableDescription(string description)
        {
            ArgumentNullException.ThrowIfNull(description);
            var plain = Plain(description);
            return ProblemOf(plain, "description") is { } problem
                ? throw new ArgumentException(problem)
                : plain.Length > MaximumDescriptionLength
                    ? throw new ArgumentException($"A description can have {MaximumDescriptionLength} characters at most.")
                    : plain;
        }

        /// <summary>
        /// For names nobody typed, such as one made from a place: what has no plain form becomes a space
        /// (LLInventoryObject::correctInventoryName, llinventory.cpp:363).
        /// </summary>
        internal static string Corrected(string text)
        {
            return text.All(static character => character is >= ' ' and <= '~' and not '|')
                ? text
                : string.Concat(Plain(text).EnumerateRunes().Select(static rune => rune.Value is >= ' ' and <= '~' and not '|' ? (char)rune.Value : ' ')).Trim();
        }

        private static string? ProblemOf(string text, string what)
        {
            foreach (var rune in text.EnumerateRunes())
            {
                if (Rune.IsControl(rune))
                {
                    return $"A {what} cannot have line breaks or tabs.";
                }

                if (rune.Value == '|' || rune.IsAscii == false)
                {
                    return $"The grid cannot keep {rune} in a {what}.";
                }
            }

            return null;
        }

        private static void AppendWithoutAccent(StringBuilder plain, Rune rune)
        {
            var parts = rune.ToString().IsNormalized(NormalizationForm.FormD) ? null : rune.ToString().Normalize(NormalizationForm.FormD);
            if (parts is not null && char.IsAscii(parts[0]) && parts.Skip(1).All(static part => CharUnicodeInfo.GetUnicodeCategory(part) == UnicodeCategory.NonSpacingMark))
            {
                plain.Append(parts[0]);
            }
            else if (plain.Length == 0 || char.IsAsciiLetter(plain[^1]) == false || Rune.GetUnicodeCategory(rune) != UnicodeCategory.NonSpacingMark)
            {
                plain.Append(rune.ToString());
            }
        }

        private static string? Known(int character)
        {
            return character switch
            {
                0xDF => "ss",
                0xC6 => "AE",
                0xE6 => "ae",
                0x152 => "OE",
                0x153 => "oe",
                0xD8 => "O",
                0xF8 => "o",
                0xD0 or 0x110 => "D",
                0xF0 or 0x111 => "d",
                0xDE => "Th",
                0xFE => "th",
                0x141 => "L",
                0x142 => "l",
                0x131 => "i",
                0xA0 or 0x2009 or 0x202F => " ",
                0x2010 or 0x2011 or 0x2012 or 0x2013 or 0x2014 or 0x2212 => "-",
                0x2018 or 0x2019 or 0x201A or 0xB4 => "'",
                0x201C or 0x201D or 0x201E or 0xAB or 0xBB => "\"",
                0x2026 => "...",
                0xD7 => "x",
                _ => null,
            };
        }
    }
}
