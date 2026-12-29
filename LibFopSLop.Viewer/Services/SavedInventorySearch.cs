namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What an inventory search compares the words with.</summary>
    public enum InventorySearchField
    {
        NameAndDescription,
        Maker,
        Id,
    }

    /// <summary>What the own permissions on an item have to be.</summary>
    public enum InventorySearchRights
    {
        Any,
        Copy,
        NoCopy,
        Modify,
        Transfer,
        Full,
    }

    /// <summary>Who has to have made the item (the finder's "Created by me" and "Created by others").</summary>
    public enum InventorySearchOrigin
    {
        Anyone,
        Me,
        Others,
    }

    /// <summary>A search of the inventory window kept by name; the numbers are the choices of its lists.</summary>
    public sealed record SavedInventorySearch(string Name, string Text, int Field, int Kind, int Rights, int Age, int Order, bool Trash, bool Favorites, int Origin = 0);
}
