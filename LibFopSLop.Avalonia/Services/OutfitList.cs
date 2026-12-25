using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>The saved outfits of the My Outfits folder.</summary>
    internal static class OutfitList
    {
        /// <summary>The folders at any depth below My Outfits.</summary>
        public static IReadOnlyList<InventoryFolder> Find(IReadOnlyList<InventoryFolder> folders)
        {
            var found = new Dictionary<Guid, InventoryFolder>();
            var children = folders.ToLookup(static folder => folder.ParentId);
            var pending = new Queue<Guid>(folders.Where(static folder => folder.PreferredType == MainViewModel.MyOutfitsFolderType).Select(static folder => folder.Id));
            while (pending.TryDequeue(out var parent))
            {
                foreach (var folder in children[parent])
                {
                    if (found.TryAdd(folder.Id, folder))
                    {
                        pending.Enqueue(folder.Id);
                    }
                }
            }

            return [.. found.Values];
        }

        /// <summary>The outfits whose name has every word of the filter, favourites first, then by name.</summary>
        public static IReadOnlyList<InventoryFolder> Arrange(IEnumerable<InventoryFolder> outfits, string? filter)
        {
            var words = (filter ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return [.. outfits
                .Where(outfit => words.All(word => outfit.Name.Contains(word, StringComparison.CurrentCultureIgnoreCase)))
                .OrderByDescending(static outfit => outfit.Favorite)
                .ThenBy(static outfit => outfit.Name, StringComparer.CurrentCultureIgnoreCase)];
        }

        /// <summary>
        /// One to wear by chance: not the worn one, nor a folder that only holds other outfits. With
        /// <paramref name="preferFavorites"/> a favourite, when there is one that is not worn.
        /// </summary>
        public static InventoryFolder? Pick(IReadOnlyList<InventoryFolder> outfits, IReadOnlyList<InventoryFolder> all, Guid worn, bool preferFavorites, Random random)
        {
            var holders = all.Select(static outfit => outfit.ParentId).ToHashSet();
            var choices = outfits.Where(outfit => outfit.Id != worn && holders.Contains(outfit.Id) == false).ToArray();
            if (preferFavorites && choices.Any(static outfit => outfit.Favorite))
            {
                choices = [.. choices.Where(static outfit => outfit.Favorite)];
            }

            return choices.Length == 0 ? null : choices[random.Next(choices.Length)];
        }

        /// <summary>The saved outfit being worn: the one folder the Current Outfit links to (LLAppearanceMgr::getBaseOutfitUUID).</summary>
        public static Guid WornOutfit(InventoryContents currentOutfit)
        {
            return currentOutfit.Links.FirstOrDefault(static link => link.IsFolderLink)?.TargetId ?? Guid.Empty;
        }
    }
}
