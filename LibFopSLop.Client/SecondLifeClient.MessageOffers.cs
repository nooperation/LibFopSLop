namespace LibFopSLop.Client
{
    public enum InventoryOfferSource { Resident, Object, GroupNotice }

    public sealed record InventoryOfferEvent(Guid SenderId, string SenderName, Guid TransactionId, InventoryOfferSource Source, int AssetType, Guid? ItemId, string Text) : ClientEvent;

    public sealed record InventoryOfferResponseEvent(Guid SenderId, Guid TransactionId, bool Accepted) : ClientEvent;

    /// <summary>Confirms this client's resident-offer decision through delivered-item parent readback, not a sender acknowledgement.</summary>
    public sealed record InventoryOfferHandledEvent(Guid TransactionId, Guid ItemId, bool Accepted, Guid ParentFolderId) : ClientEvent;

    public sealed record Buddy(Guid AgentId, bool Online, uint RightsTo, uint RightsFrom);

    public sealed record FriendshipOfferEvent(Guid SenderId, string SenderName, Guid TransactionId, string Text) : ClientEvent
    {
        /// <summary>The simulator that relayed the offer; answer on this region's circuit.</summary>
        public ulong SourceRegionHandle { get; init; }

        /// <summary>True for an offer delivered from offline storage; answer it through the friendship capabilities.</summary>
        public bool IsOffline { get; init; }
    }

    public sealed record FriendshipAcceptedEvent(Guid SenderId, string SenderName) : ClientEvent;

    /// <summary>Published when a peer declines a friendship offer through the deprecated IM dialog the viewer still reads.</summary>
    public sealed record FriendshipDeclinedEvent(Guid SenderId, string SenderName) : ClientEvent;
    /// <summary>Buddy presence from OnlineNotification (Low 322); the viewer applies it to tracked buddies.</summary>
    public sealed record FriendOnlineEvent(IReadOnlyList<Guid> AgentIds) : ClientEvent;

    /// <summary>Estimated global position for a tracked friend from a FindAgent reply.</summary>
    public sealed record FriendLocationEvent(Guid PreyId, double GlobalX, double GlobalY) : ClientEvent;

    /// <summary>Tracking stopped because the tracked friend's presence changed (LLAvatarTracker::processNotify).</summary>
    public sealed record FriendTrackingEndedEvent(Guid AvatarId, bool Online) : ClientEvent;

    /// <summary>Buddy presence from OfflineNotification (Low 323).</summary>
    public sealed record FriendOfflineEvent(IReadOnlyList<Guid> AgentIds) : ClientEvent;

    /// <summary>TerminateFriendship (Low 300) ends the relationship for both sides.</summary>
    public sealed record FriendshipTerminatedEvent(Guid OtherId) : ClientEvent;

    /// <summary>ChangeUserRights (Low 319) reports buddy powers granted to and from this resident.</summary>
    public sealed record FriendRightsChangedEvent(Guid AgentId, IReadOnlyList<(Guid RelatedId, uint Rights)> Rights) : ClientEvent
    {
        /// <summary>True when the peer's GRANT_MODIFY_OBJECTS bit changed from off to on for an existing buddy.</summary>
        public bool ModifyObjectsGranted { get; init; }
        /// <summary>True when the peer's GRANT_MODIFY_OBJECTS bit changed from on to off for an existing buddy.</summary>
        public bool ModifyObjectsRevoked { get; init; }
        /// <summary>The buddy's previous rights-from mask when AgentId is a resident rather than the agent.</summary>
        public uint? PreviousRightsFrom { get; init; }
        /// <summary>The rights-from mask carried by this update when AgentId is a resident rather than the agent.</summary>
        public uint? NewRightsFrom { get; init; }
    }
}
