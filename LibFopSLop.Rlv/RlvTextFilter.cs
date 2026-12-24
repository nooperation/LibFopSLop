using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace LibFopSLop.Rlv
{
    /// <summary>A nearby resident's names and the stand-in that replaces them under <c>@shownames</c>.</summary>
    public readonly record struct RlvNameReplacement(string DisplayName, string LegacyName, string Replacement);

    /// <summary>
    /// The text filters of <c>@showloc</c> and <c>@shownames</c> (RlvUtil::filterLocation, RlvUtil::filterNames):
    /// whole-word, case-insensitive replacement of region and parcel names, and of nearby residents' names, inside
    /// object chat, hover text and system messages.
    /// </summary>
    public static class RlvTextFilter
    {
        public const string HiddenRegion = "(Hidden region)";
        public const string HiddenParcel = "(Hidden parcel)";

        /// <summary>Replaces each region name (current and neighbouring) and the agent's parcel name.</summary>
        public static string FilterLocation(string text, IEnumerable<string> regionNames, string? parcelName)
        {
            ArgumentNullException.ThrowIfNull(regionNames);
            if (string.IsNullOrEmpty(text) == true)
            {
                return text;
            }

            foreach (var region in regionNames)
            {
                text = ReplaceWord(text, region, HiddenRegion);
            }

            return ReplaceWord(text, parcelName, HiddenParcel);
        }

        /// <summary>
        /// Replaces residents' display and legacy names. When the display name is part of the legacy name the legacy
        /// name goes first, otherwise the display name does, so neither leaves half a name behind; names of two
        /// characters or fewer are left alone.
        /// </summary>
        public static string FilterNames(string text, IEnumerable<RlvNameReplacement> names, bool filterLegacy = true)
        {
            ArgumentNullException.ThrowIfNull(names);
            if (string.IsNullOrEmpty(text) == true)
            {
                return text;
            }

            foreach (var name in names)
            {
                var display = name.DisplayName.Length > 2 ? name.DisplayName : null;
                var legacy = filterLegacy == true && name.LegacyName.Length > 2 ? name.LegacyName : null;
                if (name.LegacyName.Contains(name.DisplayName, StringComparison.OrdinalIgnoreCase) == true)
                {
                    text = ReplaceWord(text, legacy, name.Replacement);
                    text = ReplaceWord(text, display, name.Replacement);
                }
                else
                {
                    text = ReplaceWord(text, display, name.Replacement);
                    text = ReplaceWord(text, legacy, name.Replacement);
                }
            }

            return text;
        }

        /// <summary>
        /// Replaces whole-word occurrences, ignoring case. The edges are "not next to a word character" rather than
        /// <c>\b</c>, so names that start or end with punctuation still match.
        /// </summary>
        private static string ReplaceWord(string text, string? word, string replacement)
        {
            if (string.IsNullOrWhiteSpace(word) == true || text.Contains(word, StringComparison.OrdinalIgnoreCase) == false)
            {
                return text;
            }

            var pattern = $@"(?<!\w){Regex.Escape(word)}(?!\w)";
            return Regex.Replace(text, pattern, replacement.Replace("$", "$$", StringComparison.Ordinal), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }
}
