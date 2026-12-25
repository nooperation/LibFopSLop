using LibFopSLop.Rlv;

namespace LibFopSLop.Client
{
    public sealed partial class RlvClient
    {
        /// <summary>The first reattach waits for the simulator to save the detached object (rlvlocks.cpp onTimer, 15 s).</summary>
        private static readonly TimeSpan ReattachFirstDelay = TimeSpan.FromSeconds(15);

        /// <summary>A reattach that did not arrive is asked for again after this long (rlvlocks.cpp onTimer, 30 s).</summary>
        private static readonly TimeSpan ReattachRetryDelay = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Attempts per item. The reference retries for as long as the item is in the inventory; a limit keeps an item
        /// the simulator will not attach from being asked for forever.
        /// </summary>
        private const int ReattachAttempts = 5;

        private Dictionary<Guid, RlvWornAttachment> _lockedAttachments = [];
        private string? _lockedAttachmentsSignature;
        private readonly List<PendingReattach> _pendingReattach = [];
        private readonly List<PendingReplace> _pendingReplace = [];

        /// <summary>How long a replacing attachment may take to arrive before the others are left alone.</summary>
        private static readonly TimeSpan ReplaceArrivalLimit = TimeSpan.FromSeconds(60);

        /// <summary>
        /// An object worn in place of others while something is locked on, by its inventory item id or, when it is
        /// attached from the world, its object id; and the items worn before it.
        /// </summary>
        internal sealed record PendingReplace(Guid Id, IReadOnlySet<Guid> WornBefore, DateTimeOffset AskedAt);

        internal sealed record PendingReattach(RlvWornAttachment Attachment, DateTimeOffset DetachedAt)
        {
            public int Attempts { get; set; }

            public DateTimeOffset LastAttempt { get; set; }
        }

        /// <summary>Worn attachments a lock holds, as the watchdog last saw them, for diagnostics.</summary>
        public IReadOnlyList<Guid> LockedAttachmentIds
        {
            get
            {
                lock (_gate)
                {
                    return _lockedAttachments.Keys.ToList();
                }
            }
        }

        /// <summary>Items waiting to be put back after a locked attachment came off, for diagnostics.</summary>
        public IReadOnlyList<Guid> PendingReattachItemIds
        {
            get
            {
                lock (_gate)
                {
                    return _pendingReattach.Select(pending => pending.Attachment.ItemId).ToList();
                }
            }
        }

        /// <summary>
        /// Once a second while outfit restrictions exist: remembers which worn attachments a lock holds, so one that
        /// comes off anyway (a script detaching itself, another session, the grid) can be put back.
        /// </summary>
        private async Task RefreshLockedAttachmentsAsync(ClientSession session, CancellationToken token)
        {
            if (HasOutfitRestrictions == false)
            {
                lock (_gate)
                {
                    _lockedAttachments = [];
                    _lockedAttachmentsSignature = null;
                }

                return;
            }

            // The answer only changes with the worn attachments or the restrictions; reading the outfit every second
            // would cost a fetch every two
            var worn = GetOwnAttachments(session);
            var signature = string.Join(',', worn.Select(attachment => attachment.ObjectId).Order())
                + "|" + string.Join(',', Restrictions.FindRestrictions().Select(restriction => $"{restriction.Behavior}:{restriction.Sender}:{string.Join(';', restriction.Args)}").Order());
            lock (_gate)
            {
                if (signature == _lockedAttachmentsSignature)
                {
                    return;
                }
            }

            var map = await GetInventoryMapAsync(token).ConfigureAwait(false);
            var locked = new Dictionary<Guid, RlvWornAttachment>();
            foreach (var attachment in worn)
            {
                if (attachment.ItemId != Guid.Empty && IsLockHeld(attachment, map) == true)
                {
                    locked[attachment.ObjectId] = attachment;
                }
            }

            lock (_gate)
            {
                _lockedAttachments = locked;
                _lockedAttachmentsSignature = signature;
            }
        }

        /// <summary>
        /// A locked attachment detached while the avatar stayed (confirmed after a second, as for restrictions): it is
        /// queued to be put back and the change is reported as illegal (RlvAttachmentLockWatchdog::onDetach).
        /// </summary>
        private async Task ConfirmLockedDetachAsync(SceneEntity entity, CancellationToken token)
        {
            RlvWornAttachment attachment;
            lock (_gate)
            {
                if (_lockedAttachments.Remove(entity.Id, out attachment) == false)
                {
                    return;
                }
            }

            try
            {
                // The snapshot is up to a second old: a script that lifts its lock and then detaches at once
                // (llOwnerSay("@clear"); llDetachFromAvatar();) must not be put back. The locks are read again now, before
                // the detached object's own restrictions are dropped (RlvAttachmentLockWatchdog::onDetach checks
                // isLockedAttachment at the detach)
                if (HasOutfitRestrictions == false
                    || IsLockHeld(attachment, await GetInventoryMapAsync(token).ConfigureAwait(false)) == false)
                {
                    return;
                }

                await Task.Delay(DetachConfirmDelay, token).ConfigureAwait(false);
                var session = _client.GetActiveSessionOrNull();
                if (session is null
                    || session.CurrentLocation?.RegionHandle != entity.RegionHandle
                    || session.Objects.TryGetObserved(entity.Id, out _) == true)
                {
                    return;
                }

                lock (_gate)
                {
                    if (_pendingReattach.Any(pending => pending.Attachment.ItemId == attachment.ItemId) == false)
                    {
                        _pendingReattach.Add(new PendingReattach(attachment, DateTimeOffset.UtcNow));
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }

        /// <summary>Whether a lock holds this worn attachment, by its inventory item when the map knows it.</summary>
        private bool IsLockHeld(RlvWornAttachment attachment, InventoryMap? map)
        {
            var items = map?.GetItemsByPrimId(attachment.ObjectId) ?? [];
            return items.Count != 0
                ? items.Any(item => Permissions.CanDetach(item) == false)
                : Permissions.CanDetach(attachment.ItemId, attachment.ObjectId, null, false, RlvInventoryMapBuilder.ToRlvPoint(attachment.Point), null) == false;
        }

        /// <summary>
        /// Once a second: a pending item that is worn again is reported as reattached; one still off is attached again
        /// to its point, first after <see cref="ReattachFirstDelay"/> and then every <see cref="ReattachRetryDelay"/>.
        /// </summary>
        private async Task ReattachPendingAsync(ClientSession session, CancellationToken token)
        {
            var back = new List<PendingReattach>();
            var due = new List<PendingReattach>();
            var wornItems = GetOwnAttachments(session).Select(attachment => attachment.ItemId).ToHashSet();
            lock (_gate)
            {
                if (_pendingReattach.Count == 0)
                {
                    return;
                }

                PlanReattach(_pendingReattach, wornItems, DateTimeOffset.UtcNow, back, due);
            }

            foreach (var pending in back)
            {
                await Service.ReportReattached(RlvInventoryMapBuilder.ToRlvPoint(pending.Attachment.Point), true, token).ConfigureAwait(false);
            }

            foreach (var pending in due)
            {
                try
                {
                    await RunForcedAsync(() => _client.Appearance.AttachItemAsync(pending.Attachment.ItemId, pending.Attachment.Point, true, token)).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // The reference drops an item that is no longer in the inventory; a request that fails (the item
                    // was deleted, or was an object attached from the ground, whose item id only exists while worn)
                    // will not succeed later either
                    lock (_gate)
                    {
                        _pendingReattach.Remove(pending);
                    }

                    ActionFailed?.Invoke("reattach", exception);
                }
            }
        }

        /// <summary>
        /// Whether wearing this object in place of others must spare a locked attachment. Only its arrival tells which point
        /// it goes to, so it is added and <see cref="ReplaceUnlockedAsync"/> takes the unlocked ones off then
        /// (RLVaWearReplaceUnlocked, rlvlocks.cpp RlvAttachmentLockWatchdog::onAttach).
        /// </summary>
        internal bool ReplacesOnlyUnlocked(ClientSession session, Guid id)
        {
            if (Enabled == false || EnforceRestrictions == false || HasOutfitRestrictions == false)
            {
                return false;
            }

            var worn = GetOwnAttachments(session).Select(attachment => attachment.ItemId).ToHashSet();
            if (worn.Contains(id) == true)
            {
                return false;
            }

            lock (_gate)
            {
                _pendingReplace.RemoveAll(pending => pending.Id == id);
                _pendingReplace.Add(new PendingReplace(id, worn, DateTimeOffset.UtcNow));
            }

            return true;
        }

        private async Task ReplaceUnlockedAsync(ClientSession session, CancellationToken token)
        {
            PendingReplace[] waiting;
            lock (_gate)
            {
                _pendingReplace.RemoveAll(pending => DateTimeOffset.UtcNow - pending.AskedAt > ReplaceArrivalLimit);
                if (_pendingReplace.Count == 0)
                {
                    return;
                }

                waiting = _pendingReplace.ToArray();
            }

            var worn = GetOwnAttachments(session);
            foreach (var pending in waiting)
            {
                var toDetach = PlanReplace(pending, worn);
                if (toDetach is null)
                {
                    continue;
                }

                lock (_gate)
                {
                    _pendingReplace.Remove(pending);
                }

                var map = toDetach.Count == 0 ? null : await GetInventoryMapAsync(token).ConfigureAwait(false);
                foreach (var attachment in toDetach.Where(attachment => IsLockHeld(attachment, map) == false))
                {
                    await RunForcedAsync(() => _client.Objects.DetachAttachmentIntoInventoryAsync(attachment.ItemId, token)).ConfigureAwait(false);
                }
            }
        }

        /// <summary>What was on the point the new attachment arrived at, or null while it has not arrived.</summary>
        internal static IReadOnlyList<RlvWornAttachment>? PlanReplace(PendingReplace pending, IReadOnlyList<RlvWornAttachment> worn)
        {
            var arrived = worn.FirstOrDefault(attachment => attachment.ItemId == pending.Id || attachment.ObjectId == pending.Id);
            return arrived.ObjectId == Guid.Empty
                ? null
                : worn.Where(attachment => attachment.Point == arrived.Point && pending.WornBefore.Contains(attachment.ItemId)).ToList();
        }

        private async Task RunWatchdogAsync(CancellationToken token)
        {
            if (Enabled == false || _client.GetActiveSessionOrNull() is not { } session)
            {
                return;
            }

            try
            {
                await ReattachPendingAsync(session, token).ConfigureAwait(false);
                await ReplaceUnlockedAsync(session, token).ConfigureAwait(false);
                await RefreshLockedAttachmentsAsync(session, token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ActionFailed?.Invoke("watchdog", exception);
            }
        }

        /// <summary>
        /// Splits the pending items into those worn again (removed, to report) and those due an attach request (their
        /// attempt counted); an item whose last attempt went unanswered for a retry period is given up.
        /// </summary>
        internal static void PlanReattach(List<PendingReattach> pending, IReadOnlySet<Guid> wornItems, DateTimeOffset now, List<PendingReattach> back, List<PendingReattach> due)
        {
            back.AddRange(pending.Where(entry => wornItems.Contains(entry.Attachment.ItemId)));
            pending.RemoveAll(entry => back.Contains(entry) || (entry.Attempts >= ReattachAttempts && now - entry.LastAttempt >= ReattachRetryDelay));
            due.AddRange(pending.Where(entry => entry.Attempts == 0
                ? now - entry.DetachedAt >= ReattachFirstDelay
                : entry.Attempts < ReattachAttempts && now - entry.LastAttempt >= ReattachRetryDelay));
            foreach (var entry in due)
            {
                entry.Attempts++;
                entry.LastAttempt = now;
            }
        }

        private void ForgetWatchdogState()
        {
            lock (_gate)
            {
                _lockedAttachments = [];
                _lockedAttachmentsSignature = null;
                _pendingReattach.Clear();
                _pendingReplace.Clear();
            }
        }
    }
}
