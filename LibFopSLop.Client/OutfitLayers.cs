namespace LibFopSLop.Client
{
    /// <summary>Where a piece of clothing lies among those of its kind; 0 is next to the skin.</summary>
    public readonly record struct OutfitLayer(int WearableType, int Index, int Count);

    /// <summary>The order of clothing worn over each other, which the links of the Current Outfit folder carry in their descriptions.</summary>
    public static class OutfitLayers
    {
        /// <summary>The layer of each clothing link, by link id. Other links are left out.</summary>
        public static IReadOnlyDictionary<Guid, OutfitLayer> Find(IEnumerable<InventoryLink> links)
        {
            var found = new Dictionary<Guid, OutfitLayer>();
            foreach (var kind in links.Where(static link => link is { IsFolderLink: false, Item: { AssetType: InventoryAis.Clothing, Flags: not null } })
                .GroupBy(static link => link.Item!.Flags!.Value & 0xff))
            {
                var ordered = kind.OrderBy(link => OutfitComposition.LayerOrder(link.Description, kind.Key))
                    .ThenBy(static link => link.Name, StringComparer.Ordinal)
                    .ThenBy(static link => link.TargetId)
                    .ToArray();
                for (var index = 0; index < ordered.Length; index++)
                {
                    found[ordered[index].Id] = new OutfitLayer(kind.Key, index, ordered.Length);
                }
            }

            return found;
        }
    }
}
