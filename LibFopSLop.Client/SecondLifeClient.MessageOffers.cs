namespace LibFopSLop.Client
{
    public enum InventoryOfferSource { Resident, Object, GroupNotice }

    public sealed record InventoryOfferEvent(Guid SenderId, string SenderName, Guid TransactionId, InventoryOfferSource Source, int AssetType, Guid? ItemId, string Text) : ClientEvent;

    public sealed record InventoryOfferResponseEvent(Guid SenderId, Guid TransactionId, bool Accepted) : ClientEvent;

    public sealed record FriendshipOfferEvent(Guid SenderId, string SenderName, Guid TransactionId, string Text) : ClientEvent;

    public sealed record FriendshipAcceptedEvent(Guid SenderId, string SenderName) : ClientEvent;

    public sealed partial class SecondLifeClient
    {
        /// <summary>Queues an offer of a copyable, transferable personal item. Returns the submitted transaction ID.</summary>
        public Task<Guid> OfferInventoryItemAsync(Guid recipient, Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(recipient, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return GetConnectedSession().OfferInventoryItemAsync(recipient, itemId, cancellationToken);
        }

        /// <summary>Queues a response to a pending offer. Supply a personal inventory destination to accept, or null to decline.</summary>
        public Task RespondToInventoryOfferAsync(Guid transactionId, Guid? destinationFolderId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(transactionId, Guid.Empty);
            return GetConnectedSession().RespondToInventoryOfferAsync(transactionId, destinationFolderId, cancellationToken);
        }

        public Task OfferFriendshipAsync(Guid recipient, string text, CancellationToken cancellationToken = default)
        {
            ValidateResidentMessage(recipient, text, 1023);
            return GetConnectedSession().OfferFriendshipAsync(recipient, text, cancellationToken);
        }

        /// <summary>Queues a response to an online friendship offer.</summary>
        public Task RespondToFriendshipOfferAsync(Guid transactionId, bool accept, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(transactionId, Guid.Empty);
            return GetConnectedSession().RespondToFriendshipOfferAsync(transactionId, accept, cancellationToken);
        }
    }
}
