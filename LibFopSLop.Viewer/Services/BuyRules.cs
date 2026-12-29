using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What the buy window says about an object for sale (llfloaterbuy.cpp, llfloaterbuycontents.cpp).</summary>
    public static class BuyRules
    {
        private const uint Transfer = 0x2000;
        private const uint Modify = 0x4000;
        private const uint Copy = 0x8000;

        /// <summary>The permissions the buyer gets: those for the next owner, not those of now.</summary>
        public static string PermissionsText(uint nextOwnerMask)
        {
            return string.Join(", ",
                (nextOwnerMask & Copy) != 0 ? "copy" : "no copy",
                (nextOwnerMask & Modify) != 0 ? "modify" : "no modify",
                (nextOwnerMask & Transfer) != 0 ? "transfer" : "no transfer");
        }

        public static string WhatIsSold(ObjectSaleType type)
        {
            return type switch
            {
                ObjectSaleType.Contents => "You buy what is inside. The object itself stays here.",
                ObjectSaleType.Original => "You buy the object itself. It is yours then and stays where it is.",
                _ => "You buy a copy, which goes to your inventory.",
            };
        }

        /// <summary>What a buyer gets of the contents: items the owner may not give away stay out (llfloaterbuy.cpp:225).</summary>
        public static IReadOnlyList<BuyContent> Contents(IEnumerable<ObjectInventoryItem> items)
        {
            return items
                .Where(static item => (item.Details.Item.AssetType ?? -1) >= 0 && ((item.Details.OwnerMask ?? Transfer) & Transfer) != 0)
                .Select(static item => new BuyContent(
                    item.Details.Item.Name,
                    ViewModels.InventoryText.AssetKind(item.Details.Item.AssetType, item.Details.Item.InventoryType),
                    item.Details.NextOwnerMask is { } mask ? PermissionsText(mask) : "permissions unknown"))
                .ToArray();
        }
    }

    public sealed record BuyContent(string Name, string Kind, string Permissions)
    {
        public string Details => $"{Kind}, {Permissions}";

        public override string ToString() => $"{Name}, {Details}";
    }
}
