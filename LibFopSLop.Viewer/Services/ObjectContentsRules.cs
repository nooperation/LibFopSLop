using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What taking one item out of an object does.</summary>
    public enum ContentsTake
    {
        Refused,
        Copy,

        /// <summary>A no-copy item leaves the object.</summary>
        Move,
    }

    /// <summary>What may be done with the items in an object (LLTaskInvFVBridge, llpanelobjectinventory.cpp:180-500).</summary>
    public static class ObjectContentsRules
    {
        private const uint Transfer = (uint)ObjectPermissionBits.Transfer;
        private const uint Modify = (uint)ObjectPermissionBits.Modify;
        private const uint Copy = (uint)ObjectPermissionBits.Copy;

        private const int TextureType = 0;
        private const int SoundType = 1;
        private const int NotecardType = 7;
        private const int ScriptType = 10;
        private const int AnimationType = 20;
        private const int GestureType = 21;
        private const int SettingsType = 56;
        private const int MaterialType = 57;

        /// <summary>The rights you have: the owner's for your own items, everyone's for the rest; all when the region tells none.</summary>
        public static uint RightsOf(InventoryItemDetails details, Guid selfId)
        {
            ArgumentNullException.ThrowIfNull(details);
            var mask = details.OwnerId is null || details.OwnerId == selfId ? details.OwnerMask : details.EveryoneMask;
            return mask ?? uint.MaxValue;
        }

        public static bool AllowsCopy(uint rights) => (rights & Copy) != 0;

        public static bool AllowsModify(uint rights) => (rights & Modify) != 0;

        /// <summary>The marks after a name (getDisplayName): " (no copy)", " (no modify)", " (no transfer)".</summary>
        public static string Marks(uint rights) =>
            (AllowsCopy(rights) ? string.Empty : " (no copy)")
            + (AllowsModify(rights) ? string.Empty : " (no modify)")
            + ((rights & Transfer) != 0 ? string.Empty : " (no transfer)");

        /// <summary>startDrag: a copy needs no more than the right to copy; a no-copy item only leaves an object of yours that is not worn.</summary>
        public static ContentsTake TakeOf(uint rights, bool ownsObject, bool isAttachment)
        {
            if (AllowsCopy(rights))
            {
                return ownsObject || (rights & Transfer) != 0 ? ContentsTake.Copy : ContentsTake.Refused;
            }

            return ownsObject && isAttachment == false ? ContentsTake.Move : ContentsTake.Refused;
        }

        /// <summary>The kinds this viewer opens straight from an object: those of the official viewer, and settings.</summary>
        public static bool CanOpen(int? assetType, Guid? assetId) => assetType switch
        {
            ScriptType or NotecardType or GestureType or MaterialType or SettingsType => true,
            TextureType or SoundType or AnimationType => assetId is { } asset && asset != Guid.Empty,
            _ => false,
        };

        public static bool CanPlay(int? assetType, Guid? assetId) => assetType == SoundType && assetId is { } sound && sound != Guid.Empty;

        /// <summary>The question before no-copy items leave the object (MoveInventoryFromObject), or null when none do.</summary>
        public static string? MoveQuestion(IReadOnlyList<string> movedNames)
        {
            ArgumentNullException.ThrowIfNull(movedNames);
            return movedNames.Count switch
            {
                0 => null,
                1 => $"\"{movedNames[0]}\" is a no-copy item. It will be moved to your inventory, not copied. Move it?",
                _ => $"{movedNames.Count} of these are no-copy items. They will be moved to your inventory, not copied: {Listed(movedNames)}. Move them?",
            };
        }

        public static string DeleteQuestion(IReadOnlyList<string> names)
        {
            ArgumentNullException.ThrowIfNull(names);
            return names.Count == 1
                ? $"Delete \"{names[0]}\" from the object? It does not go to the Trash."
                : $"Delete these {names.Count} items from the object? They do not go to the Trash: {Listed(names)}.";
        }

        private static string Listed(IReadOnlyList<string> names)
        {
            const int Most = 8;
            return string.Join(", ", names.Take(Most)) + (names.Count > Most ? $" and {names.Count - Most} more" : string.Empty);
        }
    }
}
