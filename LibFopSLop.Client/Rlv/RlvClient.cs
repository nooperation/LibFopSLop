using System.Numerics;
using LibFopSLop.Rlv;

namespace LibFopSLop.Client
{
    /// <summary>One RLV command a script sent, and whether the viewer side carried it out.</summary>
    public sealed record RlvCommandResult(DateTimeOffset Time, Guid SenderId, string SenderName, string Command, bool Succeeded)
    {
        /// <summary>The exception that stopped the command, when one did.</summary>
        public Exception? Error { get; init; }
    }

    /// <summary>
    /// RestrainedLove (RLV) support for a session: scripts in the agent's own objects send <c>@command</c> lines with
    /// llOwnerSay, and this client applies them. It tracks restrictions, answers queries on the channel a script
    /// names, and carries out force commands (sit, teleport, wear, detach and so on) through the other feature
    /// clients. It is off until <see cref="Enabled"/> is set.
    /// </summary>
    /// <remarks>
    /// While on, the feature clients refuse what the restrictions forbid (see <see cref="EnforceRestrictions"/>).
    /// What is a matter of display (hidden names, the map, the inventory window, chat the user may not read) is
    /// the application's part, with <see cref="Permissions"/> and the filter methods here. What only the
    /// application knows (its camera, environment and debug settings) comes through <see cref="Host"/>.
    /// </remarks>
    public sealed partial class RlvClient
    {
        private static readonly TimeSpan MaintenanceInterval = TimeSpan.FromSeconds(1);
        private const int CollectionEveryTicks = 15;
        private const int MissesBeforeSeenObjectExpires = 2;
        private const int MissesBeforeUnseenObjectExpires = 20;
        private static readonly TimeSpan DetachConfirmDelay = TimeSpan.FromSeconds(1);

        private readonly SecondLifeClient _client;
        private readonly Lock _gate = new();
        private readonly SemaphoreSlim _commandGate = new(1, 1);
        private readonly Callbacks _callbacks;
        private CancellationTokenSource? _stop;
        private object? _lastSession;

        internal RlvClient(SecondLifeClient client)
        {
            _client = client;
            _callbacks = new Callbacks(this);
            Service = new RlvService(_callbacks, _callbacks, enabled: false);
            Service.Restrictions.RestrictionUpdated += (_, update) =>
            {
                if (update.IsNew == true && update.Restriction.Behavior == RlvRestrictionType.SetGroup)
                {
                    OnSetGroupRestrictionAdded();
                }

                RestrictionChanged?.Invoke(update.Restriction, update.IsNew);
            };
        }

        /// <summary>The protocol engine: restrictions, permissions, blacklist and command handling.</summary>
        public RlvService Service { get; }

        /// <summary>What the current restrictions allow. A host checks here before acting for the user.</summary>
        public RlvPermissionsService Permissions => Service.Permissions;

        public RlvRestrictionManager Restrictions => Service.Restrictions;

        public RlvBlacklist Blacklist => Service.Blacklist;

        /// <summary>Supplies what only the application knows. May be null; see <see cref="IRlvHost"/>.</summary>
        public IRlvHost? Host { get; set; }

        /// <summary>Raised after each command of a script's message was handled (on a thread pool thread).</summary>
        public event Action<RlvCommandResult>? CommandProcessed;

        /// <summary>Raised when a restriction is added (true) or removed (false), on a thread pool thread.</summary>
        public event Action<RlvRestriction, bool>? RestrictionChanged;

        /// <summary>A reply went out on a script's channel (a query answer or a notification): channel and text.</summary>
        public event Action<int, string>? ReplySent;

        internal void RaiseReplySent(int channel, string message)
        {
            ReplySent?.Invoke(channel, message);
        }

        /// <summary>Raised when a force command could not be carried out, with the action's name.</summary>
        public event Action<string, Exception>? ActionFailed;

        /// <summary>
        /// Turns RLV on or off. While on, owner-say lines that start with <c>@</c> are read as commands. Turning it off
        /// drops every restriction.
        /// </summary>
        public bool Enabled
        {
            get
            {
                lock (_gate)
                {
                    return _stop is not null;
                }
            }
            set
            {
                CancellationTokenSource? stopping = null;
                lock (_gate)
                {
                    if (value == (_stop is not null))
                    {
                        return;
                    }

                    if (value == true)
                    {
                        _client.ThrowIfDisposed();
                        _stop = new CancellationTokenSource();
                        Service.Enabled = true;
                        var token = _stop.Token;
                        _ = Task.Run(() => PumpChatAsync(token), CancellationToken.None);
                        _ = Task.Run(() => PumpInstantMessagesAsync(token), CancellationToken.None);
                        _ = Task.Run(() => PumpTeleportMessagesAsync(token), CancellationToken.None);
                        _ = Task.Run(() => MaintainAsync(token), CancellationToken.None);
                        _ = Task.Run(() => PumpDetachesAsync(token), CancellationToken.None);
                        _ = Task.Run(() => PumpActiveGroupAsync(token), CancellationToken.None);
                        _ = Task.Run(() => PumpInventoryOffersAsync(token), CancellationToken.None);
                        _ = Task.Run(() => PumpExperienceEventsAsync(token), CancellationToken.None);
                        _ = Task.Run(() => PumpScriptPermissionsAsync(token), CancellationToken.None);
                        _ = Task.Run(() => PumpSeatingAsync(token), CancellationToken.None);
                    }
                    else
                    {
                        stopping = _stop;
                        _stop = null;
                        Service.Enabled = false;
                    }
                }

                if (stopping is not null)
                {
                    stopping.Cancel();
                    stopping.Dispose();
                    _ = ClearAllRestrictionsAsync();
                }
            }
        }

        /// <summary>
        /// Whether <c>@version</c>, <c>@getblacklist</c>, <c>@list</c>, <c>@except</c> and <c>@stopim</c> sent as an
        /// instant message are answered. Off by default, as in viewers that make it an opt-in setting;
        /// <c>@stopim</c> from a resident <c>@startim</c> forbids is answered either way.
        /// </summary>
        public bool AnswerInstantMessageQueries
        {
            get => Service.EnableInstantMessageProcessing;
            set => Service.EnableInstantMessageProcessing = value;
        }

        /// <summary>
        /// Whether chat redirected by <c>@redirchat</c> or <c>@rediremote</c> that is too long for one message is sent
        /// as several, split at spaces, instead of cut (RLVaSplitRedirectChat, off by default as in the reference).
        /// </summary>
        public bool SplitRedirectedChat { get; set; }

        /// <summary>True when a nearby chat line is an RLV command this client consumes, so a host can hide it.</summary>
        public bool IsCommand(NearbyChatEvent chat)
        {
            ArgumentNullException.ThrowIfNull(chat);
            return Enabled == true && IsCommandLine(chat);
        }

        /// <summary>
        /// Runs a command line as if the object <paramref name="senderId"/> had sent it. A message can hold several
        /// commands separated by commas; the result is true when every one of them succeeded.
        /// </summary>
        public async Task<bool> ProcessCommandAsync(string message, Guid senderId, string senderName, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(message);
            ArgumentNullException.ThrowIfNull(senderName);
            if (Service.Enabled == false || message.StartsWith('@') == false)
            {
                return false;
            }

            await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await ResetForNewSessionAsync().ConfigureAwait(false);

                // One line's force wear and removal are sent together at its end, as the reference does
                var ownsLine = Service.BeginLine();
                var all = true;
                var lineSent = false;
                try
                {
                    foreach (var command in message[1..].Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var succeeded = false;
                        Exception? error = null;
                        try
                        {
                            succeeded = IsBlockedCommand(senderId, command) == false
                                && await Service.ProcessMessage("@" + command, senderId, senderName, cancellationToken).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception exception)
                        {
                            error = exception;
                        }

                        all &= succeeded;
                        CommandProcessed?.Invoke(new RlvCommandResult(DateTimeOffset.Now, senderId, senderName, command, succeeded) { Error = error });
                    }

                    if (ownsLine == true)
                    {
                        lineSent = true;
                        await Service.EndLineAsync(true, cancellationToken).ConfigureAwait(false);
                    }
                }
                finally
                {
                    if (ownsLine == true && lineSent == false)
                    {
                        await Service.EndLineAsync(false, cancellationToken).ConfigureAwait(false);
                    }
                }

                return all;
            }
            finally
            {
                _commandGate.Release();
            }
        }

        /// <summary>Removes every restriction, as if each object that set one had sent <c>@clear</c>.</summary>
        public async Task ClearAllRestrictionsAsync(CancellationToken cancellationToken = default)
        {
            var objects = Restrictions.GetTrackedPrimIds().ToArray();
            if (objects.Length == 0)
            {
                return;
            }

            try
            {
                await Restrictions.RemoveRestrictionsForObjects(objects, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ActionFailed?.Invoke("clear", exception);
            }
        }

        /// <summary>Forgets the cached <c>#RLV</c> folder tree and outfit, after the host changed the inventory.</summary>
        public void InvalidateInventory()
        {
            lock (_gate)
            {
                _sharedTreeAt = 0;
                _outfitAt = 0;
                _sharedFolderScanAt = 0;
            }
        }

        /// <summary>The RLV view of the inventory right now, or null when no session is connected.</summary>
        public async Task<InventoryMap?> GetInventoryMapAsync(CancellationToken cancellationToken = default)
        {
            var (found, map) = await _callbacks.TryGetInventoryMapAsync(cancellationToken).ConfigureAwait(false);
            return found ? map : null;
        }

        internal void Stop()
        {
            lock (_gate)
            {
                _stop?.Cancel();
                _stop?.Dispose();
                _stop = null;
                Service.Enabled = false;
            }
        }

        private static bool IsCommandLine(NearbyChatEvent chat)
        {
            // As in the reference, a line of three characters or fewer is not a command
            return chat.Kind == NearbyChatKind.Owner && chat.Source == ChatSource.Object && chat.Text.Length > 3 && chat.Text[0] == '@';
        }

        private async Task ResetForNewSessionAsync()
        {
            // Restrictions belong to one login. A relog starts clean; the worn scripts send theirs again when they attach
            var session = _client.GetActiveSessionOrNull();
            if (session is null || ReferenceEquals(session, _lastSession))
            {
                return;
            }

            var first = _lastSession is null;
            _lastSession = session;
            ForgetGroupState();
            if (first == false)
            {
                lock (_gate)
                {
                    _blockedObjects.Clear();
                }

                ForgetWatchdogState();
                ForgetRenameWatch();

                await ClearAllRestrictionsAsync().ConfigureAwait(false);
                InvalidateInventory();
            }
        }

        private async Task PumpChatAsync(CancellationToken token)
        {
            while (token.IsCancellationRequested == false)
            {
                try
                {
                    using var subscription = _client.Subscribe<NearbyChatEvent>(2048).BufferOnOverflow();
                    await foreach (var chat in subscription.ReadAllAsync(token).ConfigureAwait(false))
                    {
                        if (IsCommandLine(chat) == false)
                        {
                            continue;
                        }

                        var sender = ResolveCommandSender(chat.SourceId);
                        // Temporary attachments are heard only when the user allows them (llviewermessage.cpp:3179)
                        if (Service.Settings.TemporaryAttachments == false && IsOwnTemporaryAttachment(sender) == true)
                        {
                            continue;
                        }

                        await ProcessCommandAsync(chat.Text, sender, chat.SenderName, token).ConfigureAwait(false);
                    }

                    // The event hub completed: the client was disposed
                    return;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    // A subscription that fell behind ends with an error; start a new one
                    ActionFailed?.Invoke("chat", exception);
                    await DelayQuietlyAsync(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// The id a command is filed under: the root of the sender's linkset, as in the reference, so a command from a
        /// child prim of an attachment locks and clears with the attachment (whose root is what detaches).
        /// </summary>
        /// <summary>One of the avatar's attachments whose attachment item id is its own id (LLViewerObject::isTempAttachment).</summary>
        private bool IsOwnTemporaryAttachment(Guid rootId)
        {
            var session = _client.GetActiveSessionOrNull();
            return session is not null
                && session.Objects.TryGetObserved(rootId, out var root) == true
                && root.ParentLocalId != 0
                && root.ParentLocalId == session.SelfAvatarLocalId
                && root.AttachmentItemId == rootId;
        }

        private Guid ResolveCommandSender(Guid senderId)
        {
            var session = _client.GetActiveSessionOrNull();
            if (session is null || session.Objects.TryGetObserved(senderId, out var sender) == false)
            {
                return senderId;
            }

            return GetRoot(session, sender).Id;
        }

        /// <summary>
        /// Drops an attachment's restrictions as soon as it detaches: the simulator kills the object while the avatar
        /// stays in the region. The once-a-second sweep (<see cref="CollectGoneObjectsAsync"/>) still covers objects
        /// that go away any other way.
        /// </summary>
        private async Task PumpDetachesAsync(CancellationToken token)
        {
            while (token.IsCancellationRequested == false)
            {
                try
                {
                    using var subscription = _client.Subscribe<WorldObjectChangedEvent>(4096).BufferOnOverflow();
                    await foreach (var change in subscription.ReadAllAsync(token).ConfigureAwait(false))
                    {
                        if (change.Change != SceneChange.Removed || IsOwnDetach(change.Entity) == false)
                        {
                            continue;
                        }

                        ForgetBlockedObjects([change.Entity.Id]);
                        _ = ConfirmLockedDetachAsync(change.Entity, token);

                        if (Restrictions.GetTrackedPrimIds().Contains(change.Entity.Id) == false)
                        {
                            continue;
                        }

                        _ = ConfirmDetachAsync(change.Entity, token);
                    }

                    return;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    ActionFailed?.Invoke("detach", exception);
                    await DelayQuietlyAsync(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Clears a detached attachment's restrictions after a second, unless it shows up again or the avatar changed
        /// region meanwhile (a border crossing can kill attachments in the region being left).
        /// </summary>
        private async Task ConfirmDetachAsync(SceneEntity entity, CancellationToken token)
        {
            try
            {
                await Task.Delay(DetachConfirmDelay, token).ConfigureAwait(false);
                var session = _client.GetActiveSessionOrNull();
                if (session is null
                    || session.CurrentLocation?.RegionHandle != entity.RegionHandle
                    || session.Objects.TryGetObserved(entity.Id, out _) == true)
                {
                    return;
                }

                await _commandGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    await Restrictions.RemoveRestrictionsForObjects([entity.Id], token).ConfigureAwait(false);
                }
                finally
                {
                    _commandGate.Release();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                ActionFailed?.Invoke("detach", exception);
            }
        }

        /// <summary>Whether a removed object was one of the agent's own attachments, detached while the avatar stayed.</summary>
        private bool IsOwnDetach(SceneEntity entity)
        {
            var session = _client.GetActiveSessionOrNull();
            if (session is null || session.SelfAvatarLocalId == 0 || entity.ParentLocalId != session.SelfAvatarLocalId)
            {
                return false;
            }

            // A region change drops the old region's objects; only a kill in the region the avatar is in is a detach
            return session.CurrentLocation is { } location && location.RegionHandle == entity.RegionHandle;
        }

        private async Task PumpInstantMessagesAsync(CancellationToken token)
        {
            while (token.IsCancellationRequested == false)
            {
                try
                {
                    using var subscription = _client.Subscribe<InstantMessageReceivedEvent>(512).BufferOnOverflow();
                    await foreach (var message in subscription.ReadAllAsync(token).ConfigureAwait(false))
                    {
                        if (message.IsOffline == true)
                        {
                            continue;
                        }

                        try
                        {
                            // A query is eaten: answered, not shown and not refused (llimprocessing.cpp)
                            if (IsInstantMessageQuery(message.Text, message.SenderId) == true)
                            {
                                await AnswerInstantMessageQueryAsync(message, token).ConfigureAwait(false);
                                continue;
                            }

                            await RefuseInstantMessageAsync(message, token).ConfigureAwait(false);
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            ActionFailed?.Invoke("im", exception);
                        }
                    }

                    return;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    ActionFailed?.Invoke("im", exception);
                    await DelayQuietlyAsync(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                }
            }
        }

        private static async Task DelayQuietlyAsync(TimeSpan delay, CancellationToken token)
        {
            try
            {
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        private async Task MaintainAsync(CancellationToken token)
        {
            var misses = new Dictionary<Guid, int>();
            var seen = new HashSet<Guid>();
            var notifier = new ChangeNotifier(this);
            ulong region = 0;
            var tick = 0;
            while (token.IsCancellationRequested == false)
            {
                await DelayQuietlyAsync(MaintenanceInterval, token).ConfigureAwait(false);
                ForgetBlockedObjects([]);
                await CheckStandTpAsync(token).ConfigureAwait(false);
                await RunWatchdogAsync(token).ConfigureAwait(false);
                if (token.IsCancellationRequested == true)
                {
                    return;
                }

                try
                {
                    var session = _client.GetConnectedSessionOrNull();
                    if (session is null || session.SelfAvatarLocalId == 0 || session.CurrentLocation is not { } location)
                    {
                        continue;
                    }

                    if (location.RegionHandle != region)
                    {
                        // A region change resends every object; do not count the gap as a disappearance
                        region = location.RegionHandle;
                        misses.Clear();
                        notifier.Reset();
                        tick = 0;
                        continue;
                    }

                    await notifier.TickAsync(session, location.RegionHandle, token).ConfigureAwait(false);
                    await WatchForRenameAsync(session, location.RegionHandle, token).ConfigureAwait(false);

                    if (++tick % CollectionEveryTicks == 0)
                    {
                        await CollectGoneObjectsAsync(session, misses, seen, token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    ActionFailed?.Invoke("maintenance", exception);
                }
            }
        }

        /// <summary>
        /// Drops the restrictions of objects that are gone (a detached attachment, a derezzed object). An object
        /// seen before expires after two checks without it; one never seen (rezzed out of range) gets twenty.
        /// </summary>
        private async Task CollectGoneObjectsAsync(ClientSession session, Dictionary<Guid, int> misses, HashSet<Guid> seen, CancellationToken token)
        {
            List<Guid>? gone = null;
            var tracked = Restrictions.GetTrackedPrimIds().ToHashSet();
            foreach (var id in tracked)
            {
                if (session.Objects.TryGetObserved(id, out _) == true)
                {
                    seen.Add(id);
                    misses.Remove(id);
                    continue;
                }

                var count = misses.GetValueOrDefault(id) + 1;
                misses[id] = count;
                if (count >= (seen.Contains(id) ? MissesBeforeSeenObjectExpires : MissesBeforeUnseenObjectExpires))
                {
                    (gone ??= []).Add(id);
                }
            }

            foreach (var id in misses.Keys.Where(id => tracked.Contains(id) == false).ToArray())
            {
                misses.Remove(id);
            }

            seen.IntersectWith(tracked);
            if (gone is null)
            {
                return;
            }

            foreach (var id in gone)
            {
                misses.Remove(id);
                seen.Remove(id);
            }

            await Restrictions.RemoveRestrictionsForObjects(gone, token).ConfigureAwait(false);
        }

        private List<RlvWornAttachment> GetOwnAttachments(ClientSession session)
        {
            var attachments = new List<RlvWornAttachment>();
            if (session.CurrentLocation is not { } location)
            {
                return attachments;
            }

            foreach (var child in session.Objects.GetChildrenOf(location.RegionHandle, session.SelfAvatarLocalId))
            {
                if (child.AttachmentState is not { } state || AttachmentStateCodec.IsAttachment(state) == false)
                {
                    continue;
                }

                attachments.Add(new RlvWornAttachment(child.AttachmentItemId, child.Id, AttachmentStateCodec.Decode(state)));
            }

            return attachments;
        }

        /// <summary>The root of the object the avatar sits on, or null when it is not seated on an object.</summary>
        private static Guid? GetSeatId(ClientSession session)
        {
            var parent = session.SelfAvatarParentLocalId;
            if (parent == 0 || session.CurrentLocation is not { } location)
            {
                return null;
            }

            return session.Objects.TryGetRootByLocalId(location.RegionHandle, parent, out var root) == true ? root.Id : null;
        }

        private bool IsSitting(ClientSession session)
        {
            if (Host?.IsSitting is { } sitting)
            {
                return sitting;
            }

            return session.IsAvatarSitting();
        }

        /// <summary>
        /// Watches the seat, the attachments and the worn clothing layers once a second while a script asked for
        /// <c>@notify</c>, and reports the changes so the service can send the sat/unsat, attached/detached and
        /// worn/unworn notifications. Layers are read again from the Current Outfit Folder when the outfit version in
        /// the simulator's appearance message moves.
        /// </summary>
        private sealed class ChangeNotifier(RlvClient owner)
        {
            private bool _primed;
            private bool _sitting;
            private Guid? _seat;
            private Dictionary<Guid, RlvWornAttachment> _attachments = [];
            private int? _outfitVersion;
            private Dictionary<Guid, WornLayer>? _layers;

            private readonly record struct WornLayer(RlvWearableType Layer, Guid Folder, bool Shared);

            public void Reset()
            {
                _primed = false;
                _layers = null;
                _outfitVersion = null;
            }

            public async Task TickAsync(ClientSession session, ulong regionHandle, CancellationToken token)
            {
                if (owner.Restrictions.GetRestrictionsByType(RlvRestrictionType.Notify).Count == 0)
                {
                    _primed = false;
                    return;
                }

                var seat = GetSeatId(session);
                var sitting = seat is not null || owner.IsSitting(session);
                var attachments = new Dictionary<Guid, RlvWornAttachment>();
                foreach (var attachment in owner.GetOwnAttachments(session))
                {
                    attachments[attachment.ObjectId] = attachment;
                }

                if (_primed == false)
                {
                    _primed = true;
                    _sitting = sitting;
                    _seat = seat;
                    _attachments = attachments;
                    _outfitVersion = session.SelfAppearanceSnapshot?.CofVersion;
                    _layers = GetWornLayers(await owner.GetInventoryMapAsync(token).ConfigureAwait(false));
                    return;
                }

                var service = owner.Service;
                if (sitting != _sitting || seat != _seat)
                {
                    if (_sitting == true)
                    {
                        await service.ReportUnsit(_seat, token).ConfigureAwait(false);
                    }

                    if (sitting == true)
                    {
                        await service.ReportSit(seat, token).ConfigureAwait(false);
                    }

                    _sitting = sitting;
                    _seat = seat;
                }

                var previous = _attachments;
                _attachments = attachments;
                List<RlvWornAttachment>? added = null;
                List<RlvWornAttachment>? removed = null;
                foreach (var attachment in attachments.Values)
                {
                    if (previous.ContainsKey(attachment.ObjectId) == false)
                    {
                        (added ??= []).Add(attachment);
                    }
                }

                foreach (var attachment in previous.Values)
                {
                    if (attachments.ContainsKey(attachment.ObjectId) == false)
                    {
                        (removed ??= []).Add(attachment);
                    }
                }

                var outfitVersion = session.SelfAppearanceSnapshot?.CofVersion;
                var outfitMoved = outfitVersion != _outfitVersion;
                if (added is null && removed is null && outfitMoved == false)
                {
                    return;
                }

                owner.InvalidateOutfit();
                var map = await owner.GetInventoryMapAsync(token).ConfigureAwait(false);
                if (map is not null && added?.Any(attachment => attachment.ItemId != Guid.Empty && map.Items.ContainsKey(attachment.ItemId) == false) == true
                    && owner.IsSharedTreeOlderThan(SharedTreeRecheckMilliseconds) == true)
                {
                    // An item just moved into #RLV can be missing from a tree read up to 15 s ago: read it again once
                    owner.InvalidateSharedTree();
                    map = await owner.GetInventoryMapAsync(token).ConfigureAwait(false);
                }
                if (outfitMoved == true && GetWornLayers(map) is { } layers)
                {
                    _outfitVersion = outfitVersion;
                    var previousLayers = _layers;
                    _layers = layers;
                    if (previousLayers is not null)
                    {
                        await ReportLayerChangesAsync(service, previousLayers, layers, token).ConfigureAwait(false);
                    }
                }

                foreach (var attachment in removed ?? [])
                {
                    var (folder, shared) = FindFolder(map, attachment.ItemId);
                    await service.ReportItemDetached(
                        attachment.ItemId, attachment.ObjectId, folder, shared, RlvInventoryMapBuilder.ToRlvPoint(attachment.Point), token).ConfigureAwait(false);
                }

                foreach (var attachment in added ?? [])
                {
                    var (folder, shared) = FindFolder(map, attachment.ItemId);
                    await service.ReportItemAttached(folder, shared, RlvInventoryMapBuilder.ToRlvPoint(attachment.Point), token).ConfigureAwait(false);
                }
            }

            private static Dictionary<Guid, WornLayer>? GetWornLayers(InventoryMap? map)
            {
                if (map is null)
                {
                    return null;
                }

                var layers = new Dictionary<Guid, WornLayer>();
                foreach (var item in map.Items.Values.SelectMany(items => items).Concat(map.ExternalItems.Values))
                {
                    if (item.WornOn is { } layer && layers.ContainsKey(item.Id) == false)
                    {
                        layers[item.Id] = item.Folder is not null
                            ? new WornLayer(layer, item.Folder.Id, true)
                            : new WornLayer(layer, item.FolderId ?? Guid.Empty, false);
                    }
                }

                return layers;
            }

            private static async Task ReportLayerChangesAsync(RlvService service, Dictionary<Guid, WornLayer> previous, Dictionary<Guid, WornLayer> current, CancellationToken token)
            {
                foreach (var (itemId, worn) in previous)
                {
                    if (current.ContainsKey(itemId) == false)
                    {
                        await service.ReportItemUnworn(itemId, worn.Folder, worn.Shared, worn.Layer, token).ConfigureAwait(false);
                    }
                }

                foreach (var (itemId, worn) in current)
                {
                    if (previous.ContainsKey(itemId) == false)
                    {
                        await service.ReportItemWorn(worn.Folder, worn.Shared, worn.Layer, token).ConfigureAwait(false);
                    }
                }
            }

            private static (Guid Folder, bool Shared) FindFolder(InventoryMap? map, Guid itemId)
            {
                if (map is null || itemId == Guid.Empty)
                {
                    return (Guid.Empty, false);
                }

                foreach (var item in map.GetItemsById(itemId))
                {
                    if (item.Folder is not null)
                    {
                        return (item.Folder.Id, true);
                    }

                    if (item.FolderId is { } external)
                    {
                        return (external, false);
                    }
                }

                return (Guid.Empty, false);
            }
        }

        private static Vector3 HeadingToDirection(float angleRadians)
        {
            // RLV angles run clockwise from north (+Y): 0 faces north, pi/2 faces east
            return new Vector3(MathF.Sin(angleRadians), MathF.Cos(angleRadians), 0f);
        }
    }
}
