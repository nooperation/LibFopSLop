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
            Service.Restrictions.RestrictionUpdated += (_, update) => RestrictionChanged?.Invoke(update.Restriction, update.IsNew);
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
        /// Whether <c>@version</c> and <c>@getblacklist</c> sent as an instant message are answered. Off by default,
        /// as in viewers that make it an opt-in setting.
        /// </summary>
        public bool AnswerInstantMessageQueries
        {
            get => Service.EnableInstantMessageProcessing;
            set => Service.EnableInstantMessageProcessing = value;
        }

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

                var all = true;
                foreach (var command in message[1..].Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var succeeded = false;
                    Exception? error = null;
                    try
                    {
                        succeeded = await Service.ProcessMessage("@" + command, senderId, senderName, cancellationToken).ConfigureAwait(false);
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
            return chat.Kind == NearbyChatKind.Owner && chat.Source == ChatSource.Object && chat.Text.Length > 1 && chat.Text[0] == '@';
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
            if (first == false)
            {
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

                        await ProcessCommandAsync(chat.Text, chat.SourceId, chat.SenderName, token).ConfigureAwait(false);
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
                            if (message.Text.StartsWith('@') == true)
                            {
                                await Service.ProcessInstantMessage(message.Text, message.SenderId, token).ConfigureAwait(false);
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
        /// Watches the seat and the attachments once a second while a script asked for <c>@notify</c>, and reports
        /// the changes so the service can send the sat/unsat and attached/detached notifications.
        /// </summary>
        private sealed class ChangeNotifier(RlvClient owner)
        {
            private bool _primed;
            private bool _sitting;
            private Guid? _seat;
            private Dictionary<Guid, RlvWornAttachment> _attachments = [];

            public void Reset()
            {
                _primed = false;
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

                if (added is null && removed is null)
                {
                    return;
                }

                owner.InvalidateOutfit();
                var map = await owner.GetInventoryMapAsync(token).ConfigureAwait(false);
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
