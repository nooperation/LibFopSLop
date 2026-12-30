using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    public enum WornKind
    {
        Attached,
        Clothing,
        Body,
        Other,
    }

    /// <summary>One thing somebody wears. The body itself can be exchanged, not taken off.</summary>
    public sealed record WornThing(Guid LinkId, string Name, WornKind Kind)
    {
        public bool CanTakeOff => Kind != WornKind.Body;
    }

    /// <summary>The Current Outfit for a small screen: what is attached, the clothes, the body.</summary>
    public static class WornThings
    {
        private const int GestureAsset = 21;

        /// <summary>By kind, then by name. Gestures are active, not worn, and the link to the saved outfit is no thing.</summary>
        public static IReadOnlyList<WornThing> Of(InventoryContents currentOutfit)
        {
            ArgumentNullException.ThrowIfNull(currentOutfit);
            return
            [
                .. currentOutfit.Links
                    .Where(static link => link.IsFolderLink == false && link.Item?.AssetType != GestureAsset)
                    .Select(static link => new WornThing(link.Id, string.IsNullOrWhiteSpace(link.Item?.Name) ? link.Name : link.Item.Name, KindOf(link.Item?.AssetType)))
                    .OrderBy(static thing => thing.Kind)
                    .ThenBy(static thing => thing.Name, StringComparer.CurrentCultureIgnoreCase),
            ];
        }

        private static WornKind KindOf(int? assetType) => assetType switch
        {
            6 => WornKind.Attached,
            5 => WornKind.Clothing,
            13 => WornKind.Body,
            _ => WornKind.Other,
        };
    }
}
