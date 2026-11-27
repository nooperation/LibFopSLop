namespace LibFopSLop.Client
{
    public enum InventoryOfferSource { Resident, Object, GroupNotice }

    public sealed record InventoryOfferEvent(Guid SenderId, string SenderName, Guid TransactionId, InventoryOfferSource Source, int AssetType, Guid? ItemId, string Text) : ClientEvent;

    public sealed record InventoryOfferResponseEvent(Guid SenderId, Guid TransactionId, bool Accepted) : ClientEvent;

    /// <summary>Confirms this client's resident-offer decision through delivered-item parent readback, not a sender acknowledgement.</summary>
    public sealed record InventoryOfferHandledEvent(Guid TransactionId, Guid ItemId, bool Accepted, Guid ParentFolderId) : ClientEvent;

    public sealed record FriendshipOfferEvent(Guid SenderId, string SenderName, Guid TransactionId, string Text) : ClientEvent;

    public sealed record FriendshipAcceptedEvent(Guid SenderId, string SenderName) : ClientEvent;
}
