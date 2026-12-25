using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    public enum InventoryFileKind
    {
        None,
        Script,
        Notecard,
        Texture,
        Landmark,
        Sound,
        Animation,
    }

    /// <summary>Which items of the inventory can be kept as files, and under what names.</summary>
    public static class InventoryFileRules
    {
        private const uint Transfer = 0x2000;
        private const uint Modify = 0x4000;
        private const uint Copy = 0x8000;
        private const uint Everything = Copy | Modify | Transfer;
        private const int LongestName = 80;

        private static readonly HashSet<string> s_deviceNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        };

        public static InventoryFileKind KindOf(InventoryItem item)
        {
            return (item.AssetType, item.InventoryType) switch
            {
                (10, _) or (null, 10) => InventoryFileKind.Script,
                (7, _) or (null, 7) => InventoryFileKind.Notecard,
                (0, _) or (null, 0 or 15) => InventoryFileKind.Texture,
                (3, _) or (null, 3) => InventoryFileKind.Landmark,
                (1, _) or (null, 1) => InventoryFileKind.Sound,
                (20, _) or (null, 19) => InventoryFileKind.Animation,
                _ => InventoryFileKind.None,
            };
        }

        public static string ExtensionOf(InventoryFileKind kind)
        {
            return kind switch
            {
                InventoryFileKind.Script => ".lsl",
                InventoryFileKind.Texture => ".png",
                InventoryFileKind.Landmark => ".url",
                InventoryFileKind.Sound => ".ogg",
                InventoryFileKind.Animation => ".anim",
                _ => ".txt",
            };
        }

        /// <summary>
        /// Why an item may not be saved, or null. Textures need full permissions as for Save As
        /// (llinventorybridge.cpp:6290-6305), scripts what reading them needs. The official viewer saves no sounds and
        /// animations at all, so here only the user's own creations are saved.
        /// </summary>
        public static string? Refusal(InventoryItem item, Guid self)
        {
            var mask = item.OwnerMask ?? item.BaseMask;
            switch (KindOf(item))
            {
                case InventoryFileKind.Script:
                    return mask is { } script && (script & (Copy | Modify)) != (Copy | Modify) ? "You may not read this script." : null;
                case InventoryFileKind.Notecard:
                    return mask is { } notecard && (notecard & Copy) == 0 ? "You may not copy this notecard." : null;
                case InventoryFileKind.Texture:
                    return HasEverything(mask) ? null : "Only textures you may copy, modify and transfer can be saved.";
                case InventoryFileKind.Sound:
                case InventoryFileKind.Animation:
                    return HasEverything(mask) && item.CreatorId == self ? null : "Only sounds and animations you made yourself can be saved.";
                case InventoryFileKind.Landmark:
                    return null;
                default:
                    return "This kind of item cannot be a file.";
            }
        }

        private static bool HasEverything(uint? mask) => mask is { } value && (value & Everything) == Everything;

        /// <summary>A name that Windows takes for a file or folder. Names of items come from other people.</summary>
        public static string SafeName(string name)
        {
            const string Illegal = "\\/:*?\"<>|";
            var characters = name.Select(static one => char.IsControl(one) || Illegal.Contains(one) ? '_' : one).ToArray();
            var safe = new string(characters).Trim();
            if (safe.Length > LongestName)
            {
                // Not through the middle of an emoji
                var length = char.IsHighSurrogate(safe[LongestName - 1]) ? LongestName - 1 : LongestName;
                safe = safe[..length];
            }

            safe = safe.TrimEnd('.', ' ');
            if (safe.Length == 0)
            {
                return "_";
            }

            var stem = safe.Split('.')[0].TrimEnd();
            return s_deviceNames.Contains(stem) ? $"_{safe}" : safe;
        }

        /// <summary>The name, with a number when the folder has one like it already.</summary>
        public static string UniqueName(string name, string extension, HashSet<string> taken)
        {
            var candidate = name + extension;
            for (var number = 2; taken.Add(candidate) == false; number++)
            {
                candidate = $"{name} ({number}){extension}";
            }

            return candidate;
        }
    }
}
