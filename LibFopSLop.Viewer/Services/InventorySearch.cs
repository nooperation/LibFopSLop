using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What an inventory search looks for. <paramref name="NewerThan"/> is Unix seconds, or null for any age.</summary>
    public sealed record InventorySearch(string Text, int Kind, long? NewerThan, bool OnlyFavorites = false)
    {
        private readonly string[] _words = Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        public InventorySearchField Field { get; init; }

        public InventorySearchRights Rights { get; init; }

        public InventorySearchOrigin Origin { get; init; }

        public Guid Self { get; init; }

        /// <summary>The name of a maker, or null when it is not known yet.</summary>
        public Func<Guid, string?>? FindMaker { get; init; }

        /// <summary>The user's own note on an item.</summary>
        public Func<Guid, string?>? FindNote { get; init; }

        /// <summary>Whether there is anything to look for; a search for everything shows nothing.</summary>
        public bool IsEmpty => _words.Length == 0 && Kind <= 1 && NewerThan is null && OnlyFavorites == false && Rights == InventorySearchRights.Any && Origin == InventorySearchOrigin.Anyone;

        /// <summary>Every word has to be in the text the search looks at, in any order.</summary>
        public bool Matches(InventoryItem item)
        {
            if (OnlyFavorites && item.Favorite == false)
            {
                return false;
            }

            if (NewerThan is { } newest && (item.CreatedAt is not { } created || created < newest))
            {
                return false;
            }

            return IsOfKind(item, Kind) && HasRights(item.OwnerMask) && HasOrigin(item.CreatorId) && Field switch
            {
                InventorySearchField.Maker => _words.Length == 0 || (item.CreatorId is { } maker && FindMaker?.Invoke(maker) is { } name && HasWords(name, string.Empty)),
                InventorySearchField.Id => HasWords(item.Id.ToString("D"), item.AssetId is { } asset ? asset.ToString("D") : string.Empty),
                _ => HasWords(item.Name, item.Description) || (FindNote?.Invoke(item.Id) is { } note && HasWords($"{item.Name}\n{note}", item.Description)),
            };
        }

        private bool HasOrigin(Guid? maker) => Origin switch
        {
            InventorySearchOrigin.Me => maker == Self,
            InventorySearchOrigin.Others => maker is { } other && other != Self,
            _ => true,
        };

        private bool HasRights(uint? mask)
        {
            const uint Transfer = 0x2000;
            const uint Modify = 0x4000;
            const uint Copy = 0x8000;
            return Rights switch
            {
                InventorySearchRights.Any => true,
                InventorySearchRights.NoCopy => mask is not null && (mask & Copy) == 0,
                InventorySearchRights.Copy => (mask & Copy) == Copy,
                InventorySearchRights.Modify => (mask & Modify) == Modify,
                InventorySearchRights.Transfer => (mask & Transfer) == Transfer,
                _ => (mask & (Copy | Modify | Transfer)) == (Copy | Modify | Transfer),
            };
        }

        public bool HasWords(string name, string description)
        {
            foreach (var word in _words)
            {
                if (name.Contains(word, StringComparison.CurrentCultureIgnoreCase) == false
                    && description.Contains(word, StringComparison.CurrentCultureIgnoreCase) == false)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>What has no kind of its own in the list, such as calling cards and meshes.</summary>
        internal const int OtherKind = 11;

        /// <summary>The kinds in the order of the inventory window's type list; 0 is every kind and 1 is folders.</summary>
        public static bool IsOfKind(InventoryItem item, int kind)
        {
            return kind switch
            {
                0 => true,
                _ => kind == KindOf(item),
            };
        }

        private static int KindOf(InventoryItem item)
        {
            return (item.AssetType, item.InventoryType) switch
            {
                (6, _) or (null, 6 or 17) => 2,
                (5 or 13, _) or (null, 18) => 3,
                (7, _) or (null, 7) => 4,
                (10, _) or (null, 10) => 5,
                (21, _) or (null, 20) => 6,
                (20, _) or (null, 19) => 7,
                (1, _) or (null, 1) => 8,
                (0, _) or (null, 0 or 15) => 9,
                (3, _) or (null, 3) => 10,
                (57, _) or (null, 26) => 12,
                (56, _) or (null, 25) => 13,
                _ => OtherKind,
            };
        }
    }
}
