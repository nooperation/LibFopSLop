using System.Collections.Concurrent;
using System.Numerics;
using LibFopSLop.Rlv;

namespace LibFopSLop.Client
{
    /// <summary>
    /// Thrown when an action the application asked for is blocked by an RLV restriction. The action was not sent.
    /// </summary>
    public sealed class RlvRestrictedException(string behaviour, string message) : InvalidOperationException(message)
    {
        /// <summary>The restriction that blocked the action, without the leading <c>@</c> (for example <c>unsit</c>).</summary>
        public string Behaviour { get; } = behaviour;
    }

    public sealed partial class RlvClient
    {
        private const int TrackedTeleportOffers = 64;
        private static readonly AsyncLocal<int> ForceDepth = new();
        private readonly ConcurrentDictionary<Guid, Guid> _teleportOfferSenders = new();
        private readonly ConcurrentQueue<Guid> _teleportOfferOrder = new();

        /// <summary>
        /// Whether the feature clients refuse what the restrictions forbid (on by default). The checks sit in the
        /// calls an application makes for the user: nearby chat, instant messages, sitting and standing, flying,
        /// teleports, touching, rezzing, wearing and removing, and changing the active group. A refused call throws
        /// <see cref="RlvRestrictedException"/>; nearby chat is rewritten or redirected the way the restrictions say.
        /// Force commands from scripts are not subject to these checks. Turn it off to apply the restrictions in the
        /// application instead, through <see cref="Permissions"/>.
        /// </summary>
        public bool EnforceRestrictions { get; set; } = true;

        private bool IsEnforcing => EnforceRestrictions == true && ForceDepth.Value == 0 && Enabled == true;

        /// <summary>Runs a script's force command; the user's restrictions do not apply inside.</summary>
        private static async Task RunForcedAsync(Func<Task> work)
        {
            ForceDepth.Value++;
            try
            {
                await work().ConfigureAwait(false);
            }
            finally
            {
                ForceDepth.Value--;
            }
        }

        /// <summary>True when the avatar sits and <c>@unsit</c> keeps it there, which also blocks every teleport.</summary>
        public bool IsHeldInSeat
        {
            get
            {
                if (Enabled == false || Permissions.CanUnsit() == true)
                {
                    return false;
                }

                var session = _client.GetActiveSessionOrNull();
                return session is not null && IsSitting(session) == true;
            }
        }

        /// <summary>Whether the user may accept this teleport offer (<c>@tplure</c>, and <c>@unsit</c> while seated).</summary>
        public bool CanAcceptTeleportOffer(Guid senderId)
        {
            return Enabled == false || (Permissions.CanTPLure(senderId) == true && IsHeldInSeat == false);
        }

        /// <summary>Whether a local teleport to this region position is allowed (<c>@sittp</c>, <c>@tplocal</c>, <c>@unsit</c>).</summary>
        public bool CanTeleportLocally(Vector3 regionPosition)
        {
            return Enabled == false || GetLocalTeleportBlock(regionPosition) is null;
        }

        /// <summary>Whether the user may sit on this object, by the same rules the client enforces.</summary>
        public bool CanSitOn(Guid objectId)
        {
            return Enabled == false || GetSitBlock(objectId) is null;
        }

        /// <summary>Whether the user may touch this object, by the same rules the client enforces.</summary>
        public bool CanTouch(Guid objectId)
        {
            return Enabled == false || IsTouchAllowed(objectId) == true;
        }

        /// <summary>Whether the user may edit this object (<c>@edit</c>, <c>@editobj</c>, <c>@editworld</c>, <c>@editattach</c>).</summary>
        public bool CanEdit(Guid objectId)
        {
            if (Enabled == false)
            {
                return true;
            }

            var session = _client.GetActiveSessionOrNull();
            if (session is null || session.Objects.TryGetObserved(objectId, out var target) == false)
            {
                return Permissions.CanEdit(RlvPermissionsService.ObjectLocation.RezzedInWorld, objectId);
            }

            var root = GetRoot(session, target);
            var location = Classify(session, root) switch
            {
                RlvPermissionsService.TouchLocation.Hud => RlvPermissionsService.ObjectLocation.Hud,
                RlvPermissionsService.TouchLocation.RezzedInWorld => RlvPermissionsService.ObjectLocation.RezzedInWorld,
                _ => RlvPermissionsService.ObjectLocation.Attached,
            };
            return Permissions.CanEdit(location, root.Id);
        }

        internal void DemandFly(bool flying)
        {
            if (flying == true && IsEnforcing == true && Permissions.CanFly() == false)
            {
                throw Blocked("fly", "Flying is blocked by an RLV restriction.");
            }
        }

        internal void DemandStand()
        {
            if (IsEnforcing == true && IsHeldInSeat == true)
            {
                throw Blocked("unsit", "Standing up is blocked by an RLV restriction.");
            }
        }

        internal void DemandSitOnGround()
        {
            if (IsEnforcing == false)
            {
                return;
            }

            if (Permissions.CanSit() == false)
            {
                throw Blocked("sit", "Sitting is blocked by an RLV restriction.");
            }

            DemandStand();
        }

        internal void DemandSitOn(Guid objectId)
        {
            if (IsEnforcing == true && GetSitBlock(objectId) is { } block)
            {
                throw block;
            }
        }

        internal void DemandTeleportToLocation()
        {
            if (IsEnforcing == false)
            {
                return;
            }

            if (Permissions.CanTpLoc() == false)
            {
                throw Blocked("tploc", "Teleporting to a location is blocked by an RLV restriction.");
            }

            DemandLeaveSeatForTeleport();
        }

        internal void DemandTeleportToLandmark(Guid landmarkId)
        {
            if (IsEnforcing == false)
            {
                return;
            }

            // An empty id is the teleport home, which stays open unless both landmark and location teleports are shut
            var blocked = landmarkId != Guid.Empty
                ? Permissions.CanTpLm() == false
                : Permissions.CanTpLm() == false && Permissions.CanTpLoc() == false;
            if (blocked == true)
            {
                throw Blocked("tplm", "Teleporting to a landmark is blocked by an RLV restriction.");
            }

            DemandLeaveSeatForTeleport();
        }

        internal void DemandTeleportToLure(Guid lureId)
        {
            if (IsEnforcing == false)
            {
                return;
            }

            Guid? sender = _teleportOfferSenders.TryGetValue(lureId, out var known) ? known : null;
            if (Permissions.CanTPLure(sender) == false)
            {
                throw Blocked("tplure", "Accepting a teleport offer is blocked by an RLV restriction.");
            }

            DemandLeaveSeatForTeleport();
        }

        internal void DemandLocalTeleport(Vector3 regionPosition)
        {
            if (IsEnforcing == true && GetLocalTeleportBlock(regionPosition) is { } block)
            {
                throw block;
            }
        }

        internal void DemandTouch(Guid objectId)
        {
            if (IsEnforcing == true && IsTouchAllowed(objectId) == false)
            {
                throw Blocked("touch", "Touching this object is blocked by an RLV restriction.");
            }
        }

        internal void DemandRez()
        {
            if (IsEnforcing == true && Permissions.CanRez() == false)
            {
                throw Blocked("rez", "Rezzing objects is blocked by an RLV restriction.");
            }
        }

        internal void DemandSetGroup()
        {
            if (IsEnforcing == true && Permissions.CanSetGroup() == false)
            {
                throw Blocked("setgroup", "Changing the active group is blocked by an RLV restriction.");
            }
        }

        internal void DemandSendInstantMessage(Guid recipient, string text)
        {
            if (IsEnforcing == true && Permissions.CanSendIM(text, recipient) == false)
            {
                throw Blocked("sendim", "Sending this instant message is blocked by an RLV restriction.");
            }
        }

        internal void DemandSendGroupChat(Guid groupId, string text)
        {
            if (IsEnforcing == false)
            {
                return;
            }

            var session = _client.GetActiveSessionOrNull();
            var name = session?.GroupMemberships.FirstOrDefault(group => group.GroupId == groupId)?.Name;
            if (Permissions.CanSendIM(text, groupId, name) == false)
            {
                throw Blocked("sendim", "Sending chat to this group is blocked by an RLV restriction.");
            }
        }

        /// <summary>
        /// Applies the chat restrictions to a line of nearby chat. Returns null when nothing changes; otherwise what
        /// to send, which can be nothing at all.
        /// </summary>
        internal RlvOutgoingChat? FilterNearbyChat(string text, NearbyChatKind kind, int channel)
        {
            if (IsEnforcing == false)
            {
                return null;
            }

            var volume = kind switch
            {
                NearbyChatKind.Whisper => RlvChatVolume.Whisper,
                NearbyChatKind.Shout => RlvChatVolume.Shout,
                _ => RlvChatVolume.Normal,
            };
            return Service.Chat.FilterOutgoing(text, volume, channel);
        }

        /// <summary>
        /// What a line of nearby chat becomes when it is sent now: null when it goes out unchanged, otherwise the
        /// text and volume that go out (or that nothing is said) and the channels it is redirected to. The chat
        /// client applies the same rules when the line is sent; an application uses this for its own echo.
        /// </summary>
        public RlvOutgoingChat? PreviewNearbyChat(string text, NearbyChatKind kind, int channel = 0)
        {
            ArgumentNullException.ThrowIfNull(text);
            return FilterNearbyChat(text, kind, channel);
        }

        internal static NearbyChatKind ToChatKind(RlvChatVolume volume)
        {
            return volume switch
            {
                RlvChatVolume.Whisper => NearbyChatKind.Whisper,
                RlvChatVolume.Shout => NearbyChatKind.Shout,
                _ => NearbyChatKind.Normal,
            };
        }

        /// <summary>Refuses to wear or attach items a lock forbids (<c>@addoutfit</c>, <c>@addattach</c>, locked folders).</summary>
        internal async Task DemandWearAsync(IReadOnlyCollection<Guid> itemIds, AttachmentPoint? point, CancellationToken cancellationToken)
        {
            if (IsEnforcing == false || HasOutfitRestrictions() == false)
            {
                return;
            }

            var map = await GetInventoryMapAsync(cancellationToken).ConfigureAwait(false);
            if (map is null)
            {
                return;
            }

            foreach (var id in itemIds)
            {
                var shared = map.GetItemsById(id).FirstOrDefault(item => item.Folder is not null);
                RlvWearableType? wearable = null;
                RlvAttachmentPoint? attachment = point is { } chosen && chosen != AttachmentPoint.Default
                    ? RlvInventoryMapBuilder.ToRlvPoint(chosen)
                    : null;
                if (TryGetKnownItem(id, out var known) == false && _client.GetActiveSessionOrNull() is { } session)
                {
                    // An item outside the shared folder: its type decides which layer lock applies
                    known = await session.FetchInventoryItemAsync(id, cancellationToken).ConfigureAwait(false);
                }

                if (known is not null && known.AssetType is RlvInventoryMapBuilder.ClothingAsset or RlvInventoryMapBuilder.BodyPartAsset)
                {
                    wearable = RlvInventoryMapBuilder.ToRlvWearable(known);
                }

                if (Permissions.CanAttach(shared?.FolderId, shared is not null, attachment, wearable) == false)
                {
                    throw Blocked("addoutfit", "Wearing this item is blocked by an RLV restriction.");
                }
            }
        }

        /// <summary>Refuses to take off or detach items a lock holds (<c>@remoutfit</c>, <c>@remattach</c>, <c>@detach</c>, locked folders).</summary>
        internal async Task DemandRemoveAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
        {
            if (IsEnforcing == false || HasOutfitRestrictions() == false)
            {
                return;
            }

            var map = await GetInventoryMapAsync(cancellationToken).ConfigureAwait(false);
            if (map is null)
            {
                return;
            }

            foreach (var id in itemIds)
            {
                var items = map.GetItemsById(id);
                if (items.Count == 0)
                {
                    // Not worn as far as RLV can see, so there is nothing a lock could hold
                    continue;
                }

                if (items.Any(item => Permissions.CanDetach(item) == false) == true)
                {
                    throw Blocked("remoutfit", "Removing this item is blocked by an RLV restriction.");
                }
            }
        }

        /// <summary>Refuses to detach attachments, named by their in-world object ids, that a lock holds.</summary>
        internal async Task DemandDetachObjectsAsync(IReadOnlyCollection<Guid> objectIds, CancellationToken cancellationToken)
        {
            if (IsEnforcing == false || HasOutfitRestrictions() == false)
            {
                return;
            }

            var map = await GetInventoryMapAsync(cancellationToken).ConfigureAwait(false);
            if (map is null)
            {
                return;
            }

            foreach (var id in objectIds)
            {
                var items = map.GetItemsByPrimId(id);
                var held = items.Count != 0
                    ? items.Any(item => Permissions.CanDetach(item) == false)
                    // The attachment is not matched to an inventory item yet; the object-level locks still apply
                    : Permissions.CanDetach(null, id, null, false, null, null) == false;
                if (held == true)
                {
                    throw Blocked("detach", "Detaching this attachment is blocked by an RLV restriction.");
                }
            }
        }

        /// <summary>Refuses to remove an outfit link whose item a lock holds.</summary>
        internal async Task DemandRemoveLinkAsync(Guid linkId, CancellationToken cancellationToken)
        {
            if (IsEnforcing == false || HasOutfitRestrictions() == false || _client.GetActiveSessionOrNull() is not { } session)
            {
                return;
            }

            var outfit = await GetOutfitAsync(session, cancellationToken).ConfigureAwait(false);
            var target = outfit?.Links.FirstOrDefault(link => link.Id == linkId)?.TargetId ?? linkId;
            await DemandRemoveAsync([target], cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Refuses to take off a folder while a lock holds one of the worn items in it.</summary>
        internal async Task DemandTakeOffFolderAsync(Guid folderId, CancellationToken cancellationToken)
        {
            if (IsEnforcing == false || HasOutfitRestrictions() == false)
            {
                return;
            }

            var map = await GetInventoryMapAsync(cancellationToken).ConfigureAwait(false);
            if (map is null)
            {
                return;
            }

            var worn = new List<RlvInventoryItem>();
            if (map.Folders.TryGetValue(folderId, out var shared) == true)
            {
                CollectWorn(shared, worn);
            }

            worn.AddRange(map.ExternalItems.Values.Where(item => item.FolderId == folderId && IsWorn(item) == true));
            if (worn.Any(item => Permissions.CanDetach(item) == false) == true)
            {
                throw Blocked("remoutfit", "Taking off this folder is blocked by an RLV restriction.");
            }
        }

        /// <summary>Refuses to replace the whole outfit while a lock holds anything that is worn.</summary>
        internal async Task DemandReplaceOutfitAsync(CancellationToken cancellationToken)
        {
            if (IsEnforcing == false || HasOutfitRestrictions() == false)
            {
                return;
            }

            var map = await GetInventoryMapAsync(cancellationToken).ConfigureAwait(false);
            if (map is null)
            {
                return;
            }

            var worn = new List<RlvInventoryItem>();
            CollectWorn(map.Root, worn);
            worn.AddRange(map.ExternalItems.Values.Where(item => IsWorn(item) == true));
            if (worn.Any(item => Permissions.CanDetach(item) == false) == true)
            {
                throw Blocked("remoutfit", "Replacing the outfit is blocked while an RLV restriction locks something you wear.");
            }
        }

        private static bool IsWorn(RlvInventoryItem item)
        {
            return item.WornOn is not null || item.AttachedTo is not null;
        }

        private static void CollectWorn(RlvSharedFolder folder, List<RlvInventoryItem> worn)
        {
            worn.AddRange(folder.Items.Where(item => IsWorn(item) == true));
            foreach (var child in folder.Children)
            {
                CollectWorn(child, worn);
            }
        }

        /// <summary>
        /// Runs host code as part of a script's force command, so the restrictions the user is under do not stop
        /// it. A host that hands a force command to another thread wraps the work with this.
        /// </summary>
        public Task RunAsForceCommandAsync(Func<Task> work)
        {
            ArgumentNullException.ThrowIfNull(work);
            return RunForcedAsync(work);
        }

        /// <summary>Whether a worn inventory item may be taken off, for hosts that grey out their menus.</summary>
        public async Task<bool> CanRemoveItemAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            if (Enabled == false || HasOutfitRestrictions() == false)
            {
                return true;
            }

            var map = await GetInventoryMapAsync(cancellationToken).ConfigureAwait(false);
            return map is null || map.GetItemsById(itemId).All(item => Permissions.CanDetach(item) == true);
        }

        private void RememberTeleportOffer(TeleportMessageEvent offer)
        {
            if (offer.Kind != TeleportMessageKind.Offer || offer.TransactionId == Guid.Empty)
            {
                return;
            }

            if (_teleportOfferSenders.TryAdd(offer.TransactionId, offer.SenderId) == true)
            {
                _teleportOfferOrder.Enqueue(offer.TransactionId);
                while (_teleportOfferOrder.Count > TrackedTeleportOffers && _teleportOfferOrder.TryDequeue(out var old) == true)
                {
                    _teleportOfferSenders.TryRemove(old, out _);
                }
            }
        }

        private bool HasOutfitRestrictions()
        {
            return Restrictions.FindRestrictions().Any(restriction => restriction.Behavior is
                RlvRestrictionType.Detach or RlvRestrictionType.AddAttach or RlvRestrictionType.RemAttach
                or RlvRestrictionType.AddOutfit or RlvRestrictionType.RemOutfit
                or RlvRestrictionType.DetachThis or RlvRestrictionType.DetachAllThis
                or RlvRestrictionType.AttachThis or RlvRestrictionType.AttachAllThis
                or RlvRestrictionType.UnsharedWear or RlvRestrictionType.UnsharedUnwear
                or RlvRestrictionType.SharedWear or RlvRestrictionType.SharedUnwear);
        }

        private void DemandLeaveSeatForTeleport()
        {
            if (IsHeldInSeat == true)
            {
                throw Blocked("unsit", "Teleporting is blocked while an RLV restriction keeps you seated.");
            }
        }

        private RlvRestrictedException? GetLocalTeleportBlock(Vector3 regionPosition)
        {
            if (IsHeldInSeat == true)
            {
                return Blocked("unsit", "Teleporting is blocked while an RLV restriction keeps you seated.");
            }

            var session = _client.GetActiveSessionOrNull();
            if (session?.CurrentLocation is not { } location)
            {
                return null;
            }

            var distance = Vector3.Distance(location.Position, regionPosition);
            if (Permissions.CanSitTp(out var sitLimit) == true && distance >= sitLimit)
            {
                return Blocked("sittp", "Teleporting that far is blocked by an RLV restriction.");
            }

            if (Permissions.CanTpLocal(out var localLimit) == true && distance >= localLimit)
            {
                return Blocked("tplocal", "Teleporting that far is blocked by an RLV restriction.");
            }

            return null;
        }

        private RlvRestrictedException? GetSitBlock(Guid objectId)
        {
            if (Permissions.CanSit() == false)
            {
                return Blocked("sit", "Sitting is blocked by an RLV restriction.");
            }

            var session = _client.GetActiveSessionOrNull();
            if (session is null)
            {
                return null;
            }

            // Sitting somewhere else is a way out of the seat, so the seat locks cover it too
            if (IsSitting(session) == true && (Permissions.CanUnsit() == false || Permissions.CanStandTp() == false))
            {
                return Blocked("unsit", "Changing seats is blocked by an RLV restriction.");
            }

            if (session.CurrentLocation is not { } location || session.Objects.TryGetObserved(objectId, out var target) == false)
            {
                return null;
            }

            if (GetWorldPosition(session, target) is not { } position)
            {
                return null;
            }

            var distance = Vector3.Distance(location.Position, position);
            if (Permissions.CanSitTp(out var sitLimit) == true && distance > sitLimit)
            {
                return Blocked("sittp", "Sitting on something that far away is blocked by an RLV restriction.");
            }

            if (Permissions.TryGetMaxFarTouchDistance(out var touchLimit) == true && distance > touchLimit)
            {
                return Blocked("fartouch", "Sitting on something that far away is blocked by an RLV restriction.");
            }

            return null;
        }

        private bool IsTouchAllowed(Guid objectId)
        {
            var session = _client.GetActiveSessionOrNull();
            if (session is null || session.Objects.TryGetObserved(objectId, out var target) == false)
            {
                return Permissions.CanTouch(RlvPermissionsService.TouchLocation.RezzedInWorld, objectId, null, null);
            }

            var root = GetRoot(session, target);
            var place = Classify(session, root);
            Guid? wearer = null;
            if (place == RlvPermissionsService.TouchLocation.AttachedOther
                && session.Objects.TryGetObjectByLocalId(root.RegionHandle, root.ParentLocalId, out var avatar) == true)
            {
                wearer = avatar.Id;
            }

            float? distance = null;
            if (place != RlvPermissionsService.TouchLocation.Hud
                && session.CurrentLocation is { } location
                && GetWorldPosition(session, target) is { } position)
            {
                distance = Vector3.Distance(location.Position, position);
            }

            return Permissions.CanTouch(place, root.Id, wearer, distance);
        }

        private static WorldObjectSnapshot GetRoot(ClientSession session, WorldObjectSnapshot target)
        {
            return session.Objects.TryGetRootByLocalId(target.RegionHandle, target.LocalId, out var root) == true ? root : target;
        }

        private static RlvPermissionsService.TouchLocation Classify(ClientSession session, WorldObjectSnapshot root)
        {
            if (root.AttachmentState is not { } state || AttachmentStateCodec.IsAttachment(state) == false)
            {
                return RlvPermissionsService.TouchLocation.RezzedInWorld;
            }

            if (root.ParentLocalId != session.SelfAvatarLocalId)
            {
                return RlvPermissionsService.TouchLocation.AttachedOther;
            }

            return AttachmentStateCodec.Decode(state) is >= AttachmentPoint.HudCenter2 and <= AttachmentPoint.HudBottomRight
                ? RlvPermissionsService.TouchLocation.Hud
                : RlvPermissionsService.TouchLocation.AttachedSelf;
        }

        /// <summary>The region position of an object, following a child prim or an attachment up to what carries it.</summary>
        private static Vector3? GetWorldPosition(ClientSession session, WorldObjectSnapshot target)
        {
            if (target.Position is not { } position)
            {
                return null;
            }

            if (target.ParentLocalId == 0)
            {
                return position;
            }

            if (session.Objects.TryGetObjectByLocalId(target.RegionHandle, target.ParentLocalId, out var parent) == false
                || GetWorldPosition(session, parent) is not { } parentPosition)
            {
                return null;
            }

            return parentPosition + Vector3.Transform(position, parent.Rotation ?? Quaternion.Identity);
        }

        /// <summary>Runs an action once its restriction check passed, without a state machine when the check is already done.</summary>
        internal static Task<T> Then<T>(Task demand, Func<Task<T>> action)
        {
            return demand.IsCompletedSuccessfully == true ? action() : AwaitThen(demand, action);

            static async Task<T> AwaitThen(Task demand, Func<Task<T>> action)
            {
                await demand.ConfigureAwait(false);
                return await action().ConfigureAwait(false);
            }
        }

        internal static Task Then(Task demand, Func<Task> action)
        {
            return demand.IsCompletedSuccessfully == true ? action() : AwaitThen(demand, action);

            static async Task AwaitThen(Task demand, Func<Task> action)
            {
                await demand.ConfigureAwait(false);
                await action().ConfigureAwait(false);
            }
        }

        internal void DemandAttachFromWorld(AttachmentPoint point)
        {
            if (IsEnforcing == false)
            {
                return;
            }

            RlvAttachmentPoint? target = point == AttachmentPoint.Default ? null : RlvInventoryMapBuilder.ToRlvPoint(point);
            if (Permissions.CanAttach(null, false, target, null) == false)
            {
                throw Blocked("addattach", "Attaching this object is blocked by an RLV restriction.");
            }
        }

        private static RlvRestrictedException Blocked(string behaviour, string message)
        {
            return new RlvRestrictedException(behaviour, message);
        }
    }
}
