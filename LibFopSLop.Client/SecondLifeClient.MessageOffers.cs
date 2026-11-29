namespace LibFopSLop.Client
{
    public enum InventoryOfferSource { Resident, Object, GroupNotice }

    public sealed record InventoryOfferEvent(Guid SenderId, string SenderName, Guid TransactionId, InventoryOfferSource Source, int AssetType, Guid? ItemId, string Text) : ClientEvent;

    public sealed record InventoryOfferResponseEvent(Guid SenderId, Guid TransactionId, bool Accepted) : ClientEvent;

    /// <summary>Confirms this client's resident-offer decision through delivered-item parent readback, not a sender acknowledgement.</summary>
    public sealed record InventoryOfferHandledEvent(Guid TransactionId, Guid ItemId, bool Accepted, Guid ParentFolderId) : ClientEvent;

    public sealed record FriendshipOfferEvent(Guid SenderId, string SenderName, Guid TransactionId, string Text) : ClientEvent
{
    /// <summary>The simulator that relayed the offer; answer on this region's circuit.</summary>
    public ulong SourceRegionHandle { get; init; }
}

    public sealed record FriendshipAcceptedEvent(Guid SenderId, string SenderName) : ClientEvent;

    /// <summary>Published when a peer declines a friendship offer through the deprecated IM dialog the viewer still reads.</summary>
    public sealed record FriendshipDeclinedEvent(Guid SenderId, string SenderName) : ClientEvent;
    /// <summary>Buddy presence from OnlineNotification (Low 322); the viewer applies it to tracked buddies.</summary>
    public sealed record FriendOnlineEvent(IReadOnlyList<Guid> AgentIds) : ClientEvent;

    /// <summary>Buddy presence from OfflineNotification (Low 323).</summary>
    public sealed record FriendOfflineEvent(IReadOnlyList<Guid> AgentIds) : ClientEvent;

    /// <summary>TerminateFriendship (Low 300) ends the relationship for both sides.</summary>
    public sealed record FriendshipTerminatedEvent(Guid OtherId) : ClientEvent;

    /// <summary>ChangeUserRights (Low 319) reports buddy powers granted to and from this resident.</summary>
    public sealed record FriendRightsChangedEvent(Guid AgentId, IReadOnlyList<(Guid RelatedId, uint Rights)> Rights) : ClientEvent;
}
