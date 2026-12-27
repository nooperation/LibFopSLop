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

        /// <summary>Whether the running code carries out a script's force command.</summary>
        internal bool IsInForceCommand => Enabled == true && ForceDepth.Value != 0;

        /// <summary>Refuses to call off a teleport a script forced (the reference hides the cancel button).</summary>
        internal void DemandCancelTeleport()
        {
            if (IsEnforcing == true)
            {
                throw Blocked("tpto", "Cancelling this teleport is blocked: a script forced it.");
            }
        }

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

        /// <summary>
        /// Whether clicks and the pointer pass through this object: the user chose that for objects <c>@touchthis</c>
        /// names, and nothing in the linkset holds <c>@touchme</c> (RlvActions::isTouchThisIgnored).
        /// </summary>
        public bool PassesClicksThrough(Guid objectId)
        {
            if (Enabled == false || Service.Settings.TouchThisIgnoresClicks == false)
            {
                return false;
            }

            var blocked = Restrictions.GetRestrictionsByType(RlvRestrictionType.TouchThis);
            if (blocked.Count == 0)
            {
                return false;
            }

            var session = _client.GetActiveSessionOrNull();
            var root = session is not null && session.Objects.TryGetObserved(objectId, out var target) == true
                ? GetRoot(session, target).Id
                : objectId;
            return blocked.Any(restriction => restriction.Args.Count == 1 && restriction.Args[0] is Guid id && id == root) == true
                && Restrictions.GetRestrictionsByType(RlvRestrictionType.TouchMe).Any(restriction => restriction.Sender == root) == false;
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

        /// <summary>
        /// Whether the user may delete, take or return this object (rlvCanDeleteOrReturn): it must be editable; under
        /// <c>@edit</c> or <c>@rez</c> only objects the user neither owns, may modify nor owns through a group qualify; and
        /// under <c>@unsit</c> not the object the avatar sits on.
        /// </summary>
        public bool CanDeleteOrReturn(Guid objectId)
        {
            if (Enabled == false)
            {
                return true;
            }

            if (CanEdit(objectId) == false)
            {
                return false;
            }

            var session = _client.GetActiveSessionOrNull();
            if (session is null || session.Objects.TryGetObserved(objectId, out var target) == false)
            {
                return true;
            }

            var root = GetRoot(session, target);
            var editOrRez = Restrictions.GetRestrictionsByType(RlvRestrictionType.Edit).Any(restriction => restriction.Args.Count == 0)
                || Restrictions.GetRestrictionsByType(RlvRestrictionType.Rez).Count != 0;
            const ObjectFlags userControlled = ObjectFlags.OwnedByYou | ObjectFlags.CanModify | ObjectFlags.GroupOwned;
            if (editOrRez == true && (root.Flags & userControlled) != 0)
            {
                return false;
            }

            return IsSatOnUnderUnsit(session, root) == false;
        }

        /// <summary>Whether a copy of this object may be taken: not the seat while <c>@unsit</c> holds (handle_take_copy).</summary>
        public bool CanTakeCopy(Guid objectId)
        {
            if (Enabled == false)
            {
                return true;
            }

            var session = _client.GetActiveSessionOrNull();
            if (session is null || session.Objects.TryGetObserved(objectId, out var target) == false)
            {
                return true;
            }

            return IsSatOnUnderUnsit(session, GetRoot(session, target)) == false;
        }

        /// <summary>
        /// The linkset the avatar sits on while <c>@unsit</c> or <c>@sittp</c> holds: it may not be moved, modified or have
        /// inventory dropped into it (LLSelectMgr move/modify flags, willObjectAcceptInventory).
        /// </summary>
        private bool IsHeldSeat(ClientSession session, WorldObjectSnapshot root)
        {
            return (Permissions.CanUnsit() == false || Restrictions.GetRestrictionsByType(RlvRestrictionType.SitTp).Count != 0)
                && GetSeatId(session) == root.Id;
        }

        /// <summary>Whether this object is the seat <c>@unsit</c>/<c>@sittp</c> keeps the avatar on, which edits may not move.</summary>
        public bool IsHeldSeat(Guid objectId)
        {
            if (Enabled == false || _client.GetActiveSessionOrNull() is not { } session
                || session.Objects.TryGetObserved(objectId, out var target) == false)
            {
                return false;
            }

            return IsHeldSeat(session, GetRoot(session, target));
        }

        /// <summary>Refuses to move or reshape the seat <c>@unsit</c>/<c>@sittp</c> keeps the avatar on.</summary>
        internal void DemandNotHeldSeat(IEnumerable<Guid> objectIds)
        {
            if (IsEnforcing == true && objectIds.Any(IsHeldSeat) == true)
            {
                throw Blocked("unsit", "Moving the object you sit on is blocked by an RLV restriction.");
            }
        }

        private bool IsSatOnUnderUnsit(ClientSession session, WorldObjectSnapshot root)
        {
            return Permissions.CanUnsit() == false && GetSeatId(session) == root.Id;
        }

        internal void DemandDeleteOrReturn(IEnumerable<Guid> objectIds)
        {
            if (IsEnforcing == true && objectIds.All(CanDeleteOrReturn) == false)
            {
                throw Blocked("edit", "Deleting, taking or returning this object is blocked by an RLV restriction.");
            }
        }

        internal void DemandTakeCopy(Guid objectId)
        {
            if (IsEnforcing == true && CanTakeCopy(objectId) == false)
            {
                throw Blocked("unsit", "Taking a copy of the object you sit on is blocked by an RLV restriction.");
            }
        }

        internal void DemandFly(bool flying)
        {
            if (flying == true && IsEnforcing == true && Permissions.CanFly() == false)
            {
                throw Blocked("fly", "Flying is blocked by an RLV restriction.");
            }
        }

        /// <summary>
        /// <c>@jump</c>: the up control does nothing while not flying (llagent.cpp LLAgent::moveUp); flying up is
        /// unaffected.
        /// </summary>
        internal MovementControls FilterMovementControls(MovementControls controls)
        {
            if (IsEnforcing == false || (controls & MovementControls.Up) == 0 || Permissions.CanJump() == true)
            {
                return controls;
            }

            return _client.GetActiveSessionOrNull()?.IsAgentFlying() == true ? controls : controls & ~MovementControls.Up;
        }

        /// <summary>
        /// <c>@alwaysrun</c> stops always-run being turned on, <c>@temprun</c> the temporary run (LLAgent::setAlwaysRun
        /// and setTempRun).
        /// </summary>
        internal void DemandRun(bool running, bool temporary)
        {
            if (running == false || IsEnforcing == false)
            {
                return;
            }

            if (temporary == true ? Permissions.CanTempRun() == false : Permissions.CanAlwaysRun() == false)
            {
                throw Blocked(temporary == true ? "temprun" : "alwaysrun", "Running is blocked by an RLV restriction.");
            }
        }

        /// <summary><c>@sendgesture</c>: no gesture plays (LLGestureMgr::playGesture).</summary>
        internal void DemandPlayGesture()
        {
            if (IsEnforcing == true && Permissions.CanSendGesture() == false)
            {
                throw Blocked("sendgesture", "Playing gestures is blocked by an RLV restriction.");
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
                throw Announce(block);
            }

            RecordSitSource();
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
                throw Announce(block);
            }
        }

        internal void DemandTouch(Guid objectId)
        {
            if (IsEnforcing == true && IsTouchAllowed(objectId) == false)
            {
                throw Blocked("touch", "Touching this object is blocked by an RLV restriction.");
            }
        }

        internal void DemandBuy()
        {
            if (IsEnforcing == true && Permissions.CanBuy() == false)
            {
                throw Blocked("buy", "Buying and paying objects is blocked by an RLV restriction.");
            }
        }

        internal void DemandPay()
        {
            if (IsEnforcing == true && Permissions.CanPay() == false)
            {
                throw Blocked("pay", "Paying residents is blocked by an RLV restriction.");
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
            if (IsEnforcing == true && Permissions.CanSendIM(text, recipient, null, GetAvatarDistance(recipient)) == false)
            {
                throw Blocked("sendim", "Sending this instant message is blocked by an RLV restriction.");
            }
        }

        /// <summary>
        /// <c>@share</c>/<c>@share_sec</c>: giving inventory to a resident, unless they are an exception
        /// (RlvActions::canGiveInventory, checked by every give path: drag onto an avatar, a name, an IM window, the share
        /// dialog).
        /// </summary>
        internal void DemandShare(Guid recipient)
        {
            if (IsEnforcing == true && Permissions.CanShare(recipient) == false)
            {
                throw Blocked("share", "Giving inventory to this resident is blocked by an RLV restriction.");
            }
        }

        /// <summary>Whether the user may give inventory to this resident (<c>@share</c>).</summary>
        public bool CanShare(Guid recipient)
        {
            return IsEnforcing == false || Permissions.CanShare(recipient);
        }

        /// <summary>Whether the user may start a conversation with this resident under <c>@startim</c>, <c>@startimto</c> and their distance options.</summary>
        public bool CanStartConversation(Guid agentId)
        {
            return Enabled == false || Permissions.CanStartIM(agentId, GetAvatarDistance(agentId));
        }

        /// <summary>
        /// Everyone asked into a conference must be someone the user may start a conversation with (llavataractions.cpp
        /// startConference). The reference leaves later invitations unchecked, which would get around it.
        /// </summary>
        internal void DemandStartConference(IEnumerable<Guid> residents)
        {
            if (IsEnforcing == true && residents.Any(resident => CanStartConversation(resident) == false))
            {
                throw Blocked("startim", "Starting a conversation with one or more of these residents is blocked by an RLV restriction.");
            }
        }

        /// <summary>
        /// A conference line goes out only when every other participant may be sent an IM (llfloaterimsession.cpp;
        /// with no participant list known, it does not).
        /// </summary>
        internal void DemandSendConference(Guid conferenceId, string text)
        {
            if (IsEnforcing == false || _client.GetActiveSessionOrNull() is not { } session)
            {
                return;
            }

            var self = session.AgentId;
            var others = session.GetChatSessionParticipants(conferenceId).Where(participant => participant.AgentId != self).ToList();
            if (others.Count == 0)
            {
                if (Permissions.CanSendIM(text, null) == false)
                {
                    throw Blocked("sendim", "Sending to this conference is blocked by an RLV restriction.");
                }

                return;
            }

            if (others.Any(participant => Permissions.CanSendIM(text, participant.AgentId, null, GetAvatarDistance(participant.AgentId)) == false))
            {
                throw Blocked("sendim", "Sending to this conference is blocked by an RLV restriction: someone in it may not be sent instant messages.");
            }
        }

        /// <summary>
        /// A script dialog's answer on channel 0 would be nearby chat, so <c>@sendchat</c> drops it, as the reference
        /// does (llviewermessage.cpp script dialog callback). Other channels are not checked, as in the reference.
        /// </summary>
        internal bool IsDialogReplyBlocked(ScriptDialogRequest dialog)
        {
            return IsEnforcing == true && dialog.Channel == 0 && Permissions.CanSendChat() == false;
        }

        /// <summary>Whether a typing start may be sent: not while nearby chat is redirected (RlvActions::canSendTypingStart).</summary>
        internal bool PermitsTypingStart()
        {
            return IsEnforcing == false || Service.Settings.ShowRedirectedChatTyping == true || Permissions.TryGetRedirChatChannels(out _) == false;
        }

        /// <summary>The do-not-disturb reply goes only to senders <c>@recvim</c> lets through (llimview.cpp).</summary>
        internal bool PermitsAutoResponse(Guid senderId)
        {
            return Enabled == false || Permissions.CanReceiveIM(string.Empty, senderId, null, GetAvatarDistance(senderId)) == true;
        }

        /// <summary>
        /// Whether an invitation to a chat session may be taken: a group chat the agent belongs to is not joined while
        /// <c>@recvim</c> blocks the group (llimview.cpp, conference invitations). Ad-hoc conferences are joined.
        /// </summary>
        internal bool PermitsSessionInvitation(Guid sessionId)
        {
            if (IsEnforcing == false || _client.GetActiveSessionOrNull() is not { } session)
            {
                return true;
            }

            var group = session.GroupMemberships.FirstOrDefault(membership => membership.GroupId == sessionId);
            return group is null || Permissions.CanReceiveIM(string.Empty, sessionId, group.Name) == true;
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

        /// <summary>
        /// Refuses to wear or attach items a lock forbids (<c>@addoutfit</c>, <c>@addattach</c>, locked folders), or, with
        /// <paramref name="replace"/>, items that would take the place of a locked one.
        /// </summary>
        internal async Task DemandWearAsync(IReadOnlyCollection<Guid> itemIds, AttachmentPoint? point, bool replace, CancellationToken cancellationToken)
        {
            if (IsEnforcing == false || HasOutfitRestrictions == false)
            {
                return;
            }

            if (await GetOutfitLocksAsync(cancellationToken).ConfigureAwait(false) is not { } locks)
            {
                return;
            }

            foreach (var id in itemIds)
            {
                if (TryGetKnownItem(id, out var known) == false && _client.GetActiveSessionOrNull() is { } session)
                {
                    // An item outside the shared folder: its type decides which layer lock applies
                    known = await session.FetchInventoryItemAsync(id, cancellationToken).ConfigureAwait(false);
                }

                if (locks.CanWear(id, known, point) == false)
                {
                    throw Blocked("addoutfit", "Wearing this item is blocked by an RLV restriction.");
                }

                if (replace == true && locks.CanReplace(id, known, point) == false)
                {
                    throw Blocked("remoutfit", "An RLV restriction keeps something on that this item would replace. Add it instead of wearing it.");
                }
            }
        }

        /// <summary>Whether clothing just made or received may be put on by itself, in place of what is worn.</summary>
        internal async Task<bool> PermitsWearNewClothingAsync(Guid itemId, CancellationToken cancellationToken)
        {
            if (IsEnforcing == false || _client.GetActiveSessionOrNull() is not { } session
                || await GetOutfitLocksAsync(cancellationToken).ConfigureAwait(false) is not { } locks)
            {
                return true;
            }

            return locks.CanReplace(await session.FetchInventoryItemAsync(itemId, cancellationToken).ConfigureAwait(false));
        }

        /// <summary>Refuses to copy and wear a Library item the locks would keep off; it would arrive outside <c>#RLV</c>.</summary>
        internal async Task DemandWearLibraryItemAsync(InventoryItem item, CancellationToken cancellationToken)
        {
            if (IsEnforcing == true
                && await GetOutfitLocksAsync(cancellationToken).ConfigureAwait(false) is { } locks
                && locks.CanWear(item) == false)
            {
                throw Blocked("addoutfit", "Wearing this item is blocked by an RLV restriction.");
            }
        }

        /// <summary>Refuses to take off or detach items a lock holds (<c>@remoutfit</c>, <c>@remattach</c>, <c>@detach</c>, locked folders).</summary>
        internal async Task DemandRemoveAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
        {
            if (IsEnforcing == false || HasOutfitRestrictions == false)
            {
                return;
            }

            if (await GetOutfitLocksAsync(cancellationToken).ConfigureAwait(false) is not { } locks)
            {
                return;
            }

            foreach (var id in itemIds)
            {
                if (locks.CanRemoveItem(id) == false)
                {
                    throw Blocked("remoutfit", "Removing this item is blocked by an RLV restriction.");
                }
            }
        }

        /// <summary>Refuses to detach attachments, named by their in-world object ids, that a lock holds.</summary>
        internal async Task DemandDetachObjectsAsync(IReadOnlyCollection<Guid> objectIds, CancellationToken cancellationToken)
        {
            if (await FindLockedAttachmentAsync(objectIds, cancellationToken).ConfigureAwait(false) is not null)
            {
                throw Blocked("detach", "Detaching this attachment is blocked by an RLV restriction.");
            }
        }

        /// <summary>The first of these worn attachments a lock holds on, or null.</summary>
        private async Task<Guid?> FindLockedAttachmentAsync(IReadOnlyCollection<Guid> objectIds, CancellationToken cancellationToken)
        {
            if (IsEnforcing == false || await GetOutfitLocksAsync(cancellationToken).ConfigureAwait(false) is not { } locks)
            {
                return null;
            }

            foreach (var id in objectIds)
            {
                if (locks.CanDetachObject(id) == false)
                {
                    return id;
                }
            }

            return null;
        }

        /// <summary>
        /// Putting inventory into an object (willObjectAcceptInventory): refused for a worn attachment a lock holds, and for
        /// the linkset the avatar sits on while <c>@unsit</c> or <c>@sittp</c> holds.
        /// </summary>
        internal async Task DemandInventoryDropAsync(Guid objectId, CancellationToken cancellationToken)
        {
            if (IsEnforcing == false || _client.GetActiveSessionOrNull() is not { } session
                || session.Objects.TryGetObserved(objectId, out var target) == false)
            {
                return;
            }

            var root = GetRoot(session, target);
            if (IsHeldSeat(session, root) == true)
            {
                throw Blocked("unsit", "Putting inventory into the object you sit on is blocked by an RLV restriction.");
            }

            if (Classify(session, root) is RlvPermissionsService.TouchLocation.AttachedSelf or RlvPermissionsService.TouchLocation.Hud
                && await FindLockedAttachmentAsync([root.Id], cancellationToken).ConfigureAwait(false) is not null)
            {
                throw Blocked("detach", "Putting inventory into a locked attachment is blocked by an RLV restriction.");
            }
        }

        /// <summary>Refuses to remove an outfit link whose item a lock holds.</summary>
        internal async Task DemandRemoveLinkAsync(Guid linkId, CancellationToken cancellationToken)
        {
            if (IsEnforcing == false || HasOutfitRestrictions == false || _client.GetActiveSessionOrNull() is not { } session)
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
            if (IsEnforcing == false || HasOutfitRestrictions == false)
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
            return await GetOutfitLocksAsync(cancellationToken).ConfigureAwait(false) is not { } locks || locks.CanRemoveItem(itemId);
        }

        /// <summary>What the outfit locks forbid right now, or null when nothing is locked (or no session is connected).</summary>
        public async Task<RlvOutfitLocks?> GetOutfitLocksAsync(CancellationToken cancellationToken = default)
        {
            if (Enabled == false || HasOutfitRestrictions == false)
            {
                return null;
            }

            return await GetInventoryMapAsync(cancellationToken).ConfigureAwait(false) is { } map
                ? new RlvOutfitLocks(Permissions, map)
                : null;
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

        /// <summary>Whether anything in force can lock worn or wearable items.</summary>
        public bool HasOutfitRestrictions => Restrictions.FindRestrictions().Any(restriction => restriction.Behavior is
                RlvRestrictionType.Detach or RlvRestrictionType.AddAttach or RlvRestrictionType.RemAttach
                or RlvRestrictionType.AddOutfit or RlvRestrictionType.RemOutfit
                or RlvRestrictionType.DetachThis or RlvRestrictionType.DetachAllThis
                or RlvRestrictionType.AttachThis or RlvRestrictionType.AttachAllThis
                or RlvRestrictionType.UnsharedWear or RlvRestrictionType.UnsharedUnwear
                or RlvRestrictionType.SharedWear or RlvRestrictionType.SharedUnwear);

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
                return Restricted("unsit", "Teleporting is blocked while an RLV restriction keeps you seated.");
            }

            var session = _client.GetActiveSessionOrNull();
            if (session?.CurrentLocation is not { } location)
            {
                return null;
            }

            // As in the reference: 256 m or more on the ground plane is a location teleport (@tploc); closer is local,
            // limited by @sittp and @tplocal measured in 3D
            var offset = regionPosition - location.Position;
            var groundDistance = MathF.Sqrt(offset.X * offset.X + offset.Y * offset.Y);
            if (groundDistance >= RlvPermissionsService.LocalTeleportMaxDistance)
            {
                return Permissions.CanTpLoc() == true
                    ? null
                    : Restricted("tploc", "Teleporting to a location is blocked by an RLV restriction.");
            }

            var distance = offset.Length();
            if (Permissions.CanSitTp(out var sitLimit) == true && distance >= sitLimit)
            {
                return Restricted("sittp", "Teleporting that far is blocked by an RLV restriction.");
            }

            if (Permissions.CanTpLocal(out var localLimit) == true && distance >= MathF.Min(localLimit, RlvPermissionsService.LocalTeleportMaxDistance))
            {
                return Restricted("tplocal", "Teleporting that far is blocked by an RLV restriction.");
            }

            return null;
        }

        private RlvRestrictedException? GetSitBlock(Guid objectId)
        {
            if (Permissions.CanSit() == false)
            {
                return Restricted("sit", "Sitting is blocked by an RLV restriction.");
            }

            var session = _client.GetActiveSessionOrNull();
            if (session is null)
            {
                return null;
            }

            // Sitting somewhere else is a way out of the seat, so the seat locks cover it too
            if (IsSitting(session) == true && (Permissions.CanUnsit() == false || Permissions.CanStandTp() == false))
            {
                return Restricted("unsit", "Changing seats is blocked by an RLV restriction.");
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
                return Restricted("sittp", "Sitting on something that far away is blocked by an RLV restriction.");
            }

            if (Permissions.TryGetMaxFarTouchDistance(out var touchLimit) == true && distance > touchLimit)
            {
                return Restricted("fartouch", "Sitting on something that far away is blocked by an RLV restriction.");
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
                && session.FindAvatarByLocalId(root.RegionHandle, root.ParentLocalId) is { } avatar)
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

        /// <summary>
        /// How far away a resident is, for the distance options of <c>@recvim</c>, <c>@sendim</c> and <c>@startim</c>:
        /// from their avatar when it is in view, otherwise from the region's coarse map positions; null when they are
        /// nowhere near, which the reference counts as as far as can be.
        /// </summary>
        internal float? GetAvatarDistance(Guid agentId)
        {
            if (_client.GetActiveSessionOrNull() is not { } session || session.CurrentLocation is not { } location)
            {
                return null;
            }

            if (session.FindAvatar(agentId) is { } avatar && session.GetAvatarPosition(avatar) is { } position)
            {
                var offset = RegionOffset(avatar.RegionHandle, location.RegionHandle);
                return Vector3.Distance(location.Position, position + offset);
            }

            var coarse = session.CoarseLocations;
            foreach (var row in coarse.Avatars)
            {
                if (row.AgentId == agentId)
                {
                    var offset = RegionOffset(coarse.RegionHandle != 0 ? coarse.RegionHandle : location.RegionHandle, location.RegionHandle);
                    return Vector3.Distance(location.Position, new Vector3(row.X, row.Y, row.Z * 4.0f) + offset);
                }
            }

            return null;

            static Vector3 RegionOffset(ulong from, ulong to)
            {
                return new Vector3(
                    (float)((long)(from >> 32) - (long)(to >> 32)),
                    (float)((long)(from & 0xFFFF_FFFFUL) - (long)(to & 0xFFFF_FFFFUL)),
                    0);
            }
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

            // What somebody wears is where they are; its own offset counts from a point of the body
            if (session.FindAvatarByLocalId(target.RegionHandle, target.ParentLocalId) is { } wearer)
            {
                return session.GetAvatarPosition(wearer);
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
            if (Permissions.CanAttachObject(null, false, target) == false)
            {
                throw Blocked("addattach", "Attaching this object is blocked by an RLV restriction.");
            }
        }

        /// <summary>The user tried something a restriction forbids: the behaviour and a sentence that says so.</summary>
        public event Action<string, string>? ActionBlocked;

        /// <summary>A refusal the user hears about.</summary>
        private RlvRestrictedException Blocked(string behaviour, string message)
        {
            return Announce(Restricted(behaviour, message));
        }

        internal RlvRestrictedException Announce(RlvRestrictedException refusal)
        {
            ActionBlocked?.Invoke(refusal.Behaviour, refusal.Message);
            return refusal;
        }

        private static RlvRestrictedException Restricted(string behaviour, string message)
        {
            return new RlvRestrictedException(behaviour, message);
        }
    }
}
