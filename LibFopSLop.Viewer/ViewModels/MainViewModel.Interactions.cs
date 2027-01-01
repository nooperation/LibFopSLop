using System.Diagnostics;
using LibFopSLop.Avalonia.Audio;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        public event EventHandler<ScriptDialogRequest>? ScriptDialogReceived;
        public event EventHandler<Guid>? ScriptDialogClosed;
        public event EventHandler<ScriptPermissionRequest>? ScriptPermissionReceived;
        public event EventHandler<Guid>? ScriptPermissionClosed;
        public event EventHandler<ConferenceInvitationEvent>? ConferenceInvitationReceived;
        public event EventHandler<FriendshipOfferEvent>? FriendshipOfferReceived;
        public event EventHandler<GroupInvitationEvent>? GroupInvitationReceived;
        public event EventHandler<InventoryOfferEvent>? InventoryOfferReceived;
        public event EventHandler<CallingCardOfferedEvent>? CallingCardOfferReceived;
        public event EventHandler<TeleportMessageEvent>? TeleportOfferReceived;
        public event EventHandler<SimulatorAlertEvent>? SimulatorAlertReceived;
        public event EventHandler<LoadUrlRequestedEvent>? LoadUrlReceived;
        public event EventHandler<UrlFloaterRequestedEvent>? UrlFloaterReceived;

        public string ScriptControlsStatus { get; private set; } = string.Empty;

        // Open script prompts, so the diagnostics server can list and answer the modal windows on
        // behalf of an AI agent. Entries are removed when the server closes the prompt or the viewer
        // answers it; expired entries are pruned when a new prompt arrives.
        private readonly Dictionary<Guid, ScriptDialogRequest> _pendingScriptDialogs = [];
        private readonly Dictionary<Guid, ScriptPermissionRequest> _pendingScriptPermissions = [];

        /// <summary>Script dialogs currently waiting for a reply (diagnostics `/scriptprompts`).</summary>
        public IReadOnlyCollection<ScriptDialogRequest> PendingScriptDialogs => _pendingScriptDialogs.Values;

        /// <summary>Script permission prompts currently waiting for an answer.</summary>
        public IReadOnlyCollection<ScriptPermissionRequest> PendingScriptPermissions => _pendingScriptPermissions.Values;

        internal bool TryGetPendingScriptDialog(Guid requestId, out ScriptDialogRequest request)
        {
            return _pendingScriptDialogs.TryGetValue(requestId, out request!);
        }

        internal bool TryGetPendingScriptPermission(Guid requestId, out ScriptPermissionRequest request)
        {
            return _pendingScriptPermissions.TryGetValue(requestId, out request!);
        }

        private void PruneExpiredScriptPrompts()
        {
            var now = TrueTime.UtcNow;
            foreach (var id in _pendingScriptDialogs.Where(entry => entry.Value.ExpiresAt <= now).Select(entry => entry.Key).ToArray())
            {
                _pendingScriptDialogs.Remove(id);
            }

            foreach (var id in _pendingScriptPermissions.Where(entry => entry.Value.ExpiresAt <= now).Select(entry => entry.Key).ToArray())
            {
                _pendingScriptPermissions.Remove(id);
            }
        }

        // Friendship offers waiting for an answer. Offers carry no expiry event, so they age out and
        // are keyed by sender (one pending offer per resident) for the diagnostics /offers endpoint.
        private static readonly TimeSpan FriendshipOfferLifetime = TimeSpan.FromMinutes(10);
        private readonly Dictionary<Guid, (FriendshipOfferEvent Offer, DateTimeOffset ReceivedAt)> _pendingFriendshipOffers = [];

        /// <summary>Friendship offers currently waiting for an answer.</summary>
        public IReadOnlyCollection<FriendshipOfferEvent> PendingFriendshipOffers => _pendingFriendshipOffers.Values
            .Select(entry => entry.Offer)
            .ToArray();

        internal bool TryGetPendingFriendshipOffer(Guid senderId, out FriendshipOfferEvent offer)
        {
            if (_pendingFriendshipOffers.TryGetValue(senderId, out var entry))
            {
                offer = entry.Offer;
                return true;
            }

            offer = null!;
            return false;
        }

        private void TrackFriendshipOffer(FriendshipOfferEvent offer)
        {
            var now = TrueTime.UtcNow;
            foreach (var id in _pendingFriendshipOffers
                .Where(entry => now - entry.Value.ReceivedAt > FriendshipOfferLifetime)
                .Select(entry => entry.Key)
                .ToArray())
            {
                _pendingFriendshipOffers.Remove(id);
            }

            _pendingFriendshipOffers[offer.SenderId] = (offer, now);
        }

        // Inventory and teleport offers waiting for an answer, keyed by transaction id. Their modal
        // windows block an agent, so the diagnostics /offers endpoint lists them and the
        // inventoryRespond/teleportRespond actions answer them through the same view-model methods.
        private readonly Dictionary<Guid, (InventoryOfferEvent Offer, DateTimeOffset ReceivedAt)> _pendingInventoryOffers = [];
        private readonly Dictionary<Guid, (TeleportMessageEvent Offer, DateTimeOffset ReceivedAt)> _pendingTeleportOffers = [];

        /// <summary>Inventory offers currently waiting for an answer.</summary>
        public IReadOnlyCollection<InventoryOfferEvent> PendingInventoryOffers => _pendingInventoryOffers.Values
            .Select(entry => entry.Offer)
            .ToArray();

        /// <summary>Teleport offers currently waiting for an answer.</summary>
        public IReadOnlyCollection<TeleportMessageEvent> PendingTeleportOffers => _pendingTeleportOffers.Values
            .Select(entry => entry.Offer)
            .ToArray();

        internal bool TryGetPendingInventoryOffer(Guid transactionId, out InventoryOfferEvent offer)
        {
            if (_pendingInventoryOffers.TryGetValue(transactionId, out var entry))
            {
                offer = entry.Offer;
                return true;
            }

            offer = null!;
            return false;
        }

        internal bool TryGetPendingTeleportOffer(Guid transactionId, out TeleportMessageEvent offer)
        {
            if (_pendingTeleportOffers.TryGetValue(transactionId, out var entry))
            {
                offer = entry.Offer;
                return true;
            }

            offer = null!;
            return false;
        }

        private void TrackInventoryOffer(InventoryOfferEvent offer)
        {
            var now = TrueTime.UtcNow;
            foreach (var id in _pendingInventoryOffers
                .Where(entry => now - entry.Value.ReceivedAt > FriendshipOfferLifetime)
                .Select(entry => entry.Key)
                .ToArray())
            {
                _pendingInventoryOffers.Remove(id);
            }

            if (offer.TransactionId != Guid.Empty)
            {
                _pendingInventoryOffers[offer.TransactionId] = (offer, now);
            }
        }

        private void TrackTeleportOffer(TeleportMessageEvent offer)
        {
            if (offer.Kind != TeleportMessageKind.Offer || offer.TransactionId == Guid.Empty)
            {
                // Requests and status messages have no accept/decline decision of their own here.
                return;
            }

            var now = TrueTime.UtcNow;
            foreach (var id in _pendingTeleportOffers
                .Where(entry => now - entry.Value.ReceivedAt > FriendshipOfferLifetime)
                .Select(entry => entry.Key)
                .ToArray())
            {
                _pendingTeleportOffers.Remove(id);
            }

            _pendingTeleportOffers[offer.TransactionId] = (offer, now);
        }

        private NotificationHistoryViewModel? _notificationHistory;

        /// <summary>The notification well (LLFloaterNotificationsTabbed) for this session.</summary>
        public NotificationHistoryViewModel Notifications => _notificationHistory ??= new NotificationHistoryViewModel(this);

        /// <summary>
        /// process_money_balance_reply_extended: waits for the other party's name, then posts the payment line to chat
        /// and the Transactions list. NotifyMoneySpend / NotifyMoneyReceived gate the two directions.
        /// </summary>
        private async Task NotifyPaymentAsync(MoneyBalance balance, MoneyTransaction transaction)
        {
            var when = TrueTime.Now;
            var success = balance.Success;
            if (_session.Client is not { } client
                || (transaction.SourceId == Guid.Empty && transaction.DestinationId == Guid.Empty))
            {
                return;
            }

            var youPaid = transaction.SourceId == _selfId;
            var partyId = youPaid ? transaction.DestinationId : transaction.SourceId;
            var partyIsGroup = youPaid ? transaction.DestinationIsGroup : transaction.SourceIsGroup;
            var partyName = partyIsGroup ? "a group" : "Someone";
            if (partyId != Guid.Empty)
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_sessionLifetime.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(10));
                    partyName = partyIsGroup
                        ? (client.Names.FindCachedGroupName(partyId) ?? await client.Names.ResolveGroupNameAsync(partyId, timeout.Token).ConfigureAwait(true)).Name
                        : await ShownNameAsync(client, partyId, timeout.Token).ConfigureAwait(true);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // The line still posts with a generic name, as the official SLURL would show its id.
                }
            }

            if (success && ReferenceEquals(_session.Client, client))
            {
                AddPayment(balance, transaction, partyName, when);
            }

            if (youPaid ? _settings.NotifyMoneySpend == false : _settings.NotifyMoneyReceived == false)
            {
                return;
            }

            var muted = youPaid == false && transaction.SourceId != Guid.Empty && client.Chat.IsMuted(transaction.SourceId);
            if (NotificationHistoryViewModel.DescribePayment(transaction, success, _selfId, partyName, muted) is not { } payment)
            {
                return;
            }

            AddSystemMessage(payment.Message, success ? ChatMessageKind.Notice : ChatMessageKind.Error);
            if (_settings.AnnounceNotifications == true)
            {
                Announcer.Announce(payment.Message, AnnouncementPriority.Polite);
            }

            var title = payment.NotificationName switch
            {
                "PaymentReceived" => "Payment received",
                "PaymentFailure" => "Payment failed",
                _ => "Payment sent",
            };
            Notifications.Add(new NotificationHistoryEntry(
                NotificationHistoryTab.Transactions,
                payment.NotificationName,
                title,
                payment.Message,
                partyId == Guid.Empty ? string.Empty : partyName,
                TrueTime.UtcNow,
                isCaution: success == false)
            {
                PartyId = payment.PartyId,
                PartyIsGroup = payment.PartyIsGroup,
            });
            DiagnosticsHub.Record("notification-payment", payment.Message, new { payment.NotificationName, transaction.Type, transaction.Amount, partyId });
        }

        /// <summary>
        /// Shows the offer dialog for a group notice attachment only when the reader asks for it.
        /// Opening the notice itself must never consume or accept its attachment.
        /// </summary>
        public void RequestGroupNoticeAttachmentOffer(GroupNoticeEvent notice)
        {
            if (NoticeItemOffer(notice) is not { } offer)
            {
                Announcer.Announce("The attachment is no longer available.", AnnouncementPriority.Assertive);
                return;
            }

            InventoryOfferReceived?.Invoke(this, offer);
        }

        public async Task ReplyScriptDialogAsync(ScriptDialogRequest request, int buttonIndex)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Scripts.ReplyDialogAsync(request.Id, buttonIndex, _sessionLifetime.Token).ConfigureAwait(true);
                _pendingScriptDialogs.Remove(request.Id);
                AddSystemMessage($"Answered \"{request.ObjectName}\" with button {request.Buttons[buttonIndex]}.", ChatMessageKind.System, overWorld: false);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task SubmitScriptDialogTextAsync(ScriptDialogRequest request, string text)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Scripts.SubmitTextAsync(request.Id, text, _sessionLifetime.Token).ConfigureAwait(true);
                _pendingScriptDialogs.Remove(request.Id);
                AddSystemMessage($"Submitted text to \"{request.ObjectName}\".", ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task MuteScriptDialogAsync(ScriptDialogRequest request)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Scripts.MuteDialogAsync(request.Id, _sessionLifetime.Token).ConfigureAwait(true);
                _pendingScriptDialogs.Remove(request.Id);
                AddSystemMessage($"Blocked the object \"{request.ObjectName}\".", ChatMessageKind.Notice);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public Task DismissScriptDialogAsync(ScriptDialogRequest request) => DropScriptDialogAsync(request, $"Dismissed the dialog from \"{request.ObjectName}\".");

        /// <summary>Takes a dialog away without an answer to the script.</summary>
        internal async Task DropScriptDialogAsync(ScriptDialogRequest request, string? say = null)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Scripts.DismissDialogAsync(request.Id, _sessionLifetime.Token).ConfigureAwait(true);
                _pendingScriptDialogs.Remove(request.Id);
                if (say is not null)
                {
                    AddSystemMessage(say, ChatMessageKind.System);
                }
            }
            catch (Exception exception) when (say is null || exception is ScriptDialogException)
            {
                // It ran out or its object was blocked in the meantime, which is as good: nothing to tell
                _pendingScriptDialogs.Remove(request.Id);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task AnswerScriptPermissionsAsync(ScriptPermissionRequest request, ScriptPermissions granted, bool muteObject = false)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Scripts
                    .AnswerPermissionsAsync(
                        request.Id,
                        granted,
                        new ScriptPermissionAnswerOptions(MuteObject: muteObject),
                        _sessionLifetime.Token)
                    .ConfigureAwait(true);
                _pendingScriptPermissions.Remove(request.Id);
                var answer = granted == ScriptPermissions.None
                    ? $"You gave \"{request.ObjectName}\" no permission."
                    : $"You granted {DescribePermissions(granted)} for \"{request.ObjectName}\".";
                AddSystemMessage(answer, ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task MuteScriptPermissionAsync(ScriptPermissionRequest request)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Scripts.MuteRequestAsync(request.Id, _sessionLifetime.Token).ConfigureAwait(true);
                _pendingScriptPermissions.Remove(request.Id);
                AddSystemMessage($"Blocked the object \"{request.ObjectName}\".", ChatMessageKind.Notice);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>Whether the owner of the asking object can be blocked: somebody else, whose name RLV does not hide.</summary>
        internal bool CanBlockOwner(ScriptPermissionRequest request)
        {
            return request.OwnerName.Trim().Length > 0
                && ScriptPermissionText.IsOneOf(request.OwnerName, SelfName, SelfUsername) == false
                && RlvFilterText(request.OwnerName, filterLocation: false) == request.OwnerName
                && _session.Client?.Scripts.PendingPermissions.FirstOrDefault(pending => pending.Id == request.Id)?.OwnerName == request.OwnerName;
        }

        /// <summary>
        /// Blocks who owns the asking object, after a question. That ends what all their objects ask, which blocking one object
        /// does not when they make new ones.
        /// </summary>
        public async Task BlockOwnerAsync(ScriptPermissionRequest request)
        {
            if (_session.Client is not { } client || CanBlockOwner(request) == false)
            {
                return;
            }

            // The request has only the name; the object, once its properties were read, has the id
            var owner = client.Objects.FindObserved(request.ObjectId)?.Properties?.OwnerId ?? Guid.Empty;
            if (owner == Guid.Empty)
            {
                owner = (await ResolveResidentAsync(request.OwnerName).ConfigureAwait(true))?.Id ?? Guid.Empty;
            }

            if (owner == Guid.Empty)
            {
                AddSystemMessage($"{request.OwnerName} could not be found to block. It may be a group.", ChatMessageKind.Notice);
                return;
            }

            await BlockResidentAsync(owner, request.OwnerName).ConfigureAwait(true);
        }

        public async Task AcceptConferenceInvitationAsync(ConferenceInvitationEvent invitation)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Chat.AcceptConferenceAsync(invitation.ConferenceId, _sessionLifetime.Token).ConfigureAwait(true);
                var conversation = GetOrCreateConferenceConversation(invitation.ConferenceId, ConferenceTitleFor(invitation), select: true);
                if (string.IsNullOrWhiteSpace(invitation.InitialText) == false)
                {
                    AddMessageTo(
                        conversation,
                        invitation.SenderName,
                        invitation.SenderId,
                        invitation.InitialText,
                        ChatMessageKind.Conference,
                        markUnread: false,
                        isOwn: false);
                }

                FocusComposerRequested?.Invoke(this, EventArgs.Empty);
                Announcer.Announce("Conference joined.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>The official ad-hoc conference title (strings.xml "conference-title").</summary>
        public const string DefaultConferenceTitle = "Multi-person chat";

        /// <summary>
        /// Starts an ad-hoc conference with the given residents and opens its conversation (LLIMMgr::addSession with
        /// IM_SESSION_CONFERENCE_START, as LLInventoryPanel::beginIMSession does, llinventorypanel.cpp:1753-1838).
        /// </summary>
        public async Task<Guid?> StartConferenceAsync(IReadOnlyList<Guid> members, string? title)
        {
            if (_session.Client is not { } client || members.Count == 0)
            {
                return null;
            }

            var name = string.IsNullOrWhiteSpace(title) ? DefaultConferenceTitle : title;
            try
            {
                var conferenceId = await client.Chat.StartConferenceAsync(members, _sessionLifetime.Token).ConfigureAwait(true);
                _conferenceTitles[conferenceId] = name;
                // The session-start reply can create the conversation (untitled) before this await resumes.
                var conversation = GetOrCreateConferenceConversation(conferenceId, name, select: true);
                conversation.Title = name;
                PlayUiSoundEvent(SoundIds.UiStartIm, "startIm");
                FocusComposerRequested?.Invoke(this, EventArgs.Empty);
                Announcer.Announce($"Conference started with {members.Count} {(members.Count == 1 ? "resident" : "residents")}.", AnnouncementPriority.Polite);
                DiagnosticsHub.Record("conference", "Conference started.", new { conferenceId, title = name, members });
                return conferenceId;
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("conference", "Conference start failed.", new { title = name, members, error = exception.Message });
                ReportError(exception);
                return null;
            }
        }

        public async Task DeclineConferenceInvitationAsync(ConferenceInvitationEvent invitation)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Chat.DeclineConferenceAsync(invitation.ConferenceId, cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage("Conference invitation declined.", ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task ReportAbuseAsync(
            Guid targetId,
            string name,
            byte category,
            string summary,
            string details,
            bool isObject = false)
        {
            var client = _session.Client;
            if (client is null || targetId == Guid.Empty)
            {
                return;
            }

            var location = client.Avatar.Location;
            // LLFloaterReporter::getObjectInfo corrects the region/position fields to the object's
            // region-local position; resident reports keep the agent's position.
            var position = location?.Position ?? System.Numerics.Vector3.Zero;
            if (isObject
                && client.Objects.FindObserved(targetId)?.Position is { } objectPosition)
            {
                position = objectPosition;
            }

            // menu_object.xml Manage > Report Abuse: LLFloaterReporter::showFromObject sets the
            // object id and leaves the abuser id empty; resident reports do the reverse.
            var report = new AbuseReport(
                AbuseReportType.Complaint,
                category,
                position,
                Guid.Empty,
                isObject ? targetId : Guid.Empty,
                isObject ? Guid.Empty : targetId,
                summary,
                details,
                "FopSLop Viewer");
            try
            {
                await client.Agent.ReportAbuseAsync(report, _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Abuse report about {name} submitted.", ChatMessageKind.Notice);
                Announcer.Announce($"Abuse report about {name} submitted.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task RespondToFriendshipOfferAsync(FriendshipOfferEvent offer, bool accept)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                if (offer.IsOffline == true)
                {
                    if (accept)
                    {
                        var ownName = string.IsNullOrWhiteSpace(SelfUsername) ? SelfName : SelfUsername;
                        await client.Friends.AcceptOfflineOfferAsync(offer.SenderId, ownName, _sessionLifetime.Token).ConfigureAwait(true);
                    }
                    else
                    {
                        await client.Friends.DeclineOfflineOfferAsync(offer.SenderId, _sessionLifetime.Token).ConfigureAwait(true);
                    }
                }
                else
                {
                    await client.Friends.RespondToOfferAsync(offer.TransactionId, accept, _sessionLifetime.Token).ConfigureAwait(true);
                }

                _pendingFriendshipOffers.Remove(offer.SenderId);
                AddSystemMessage(
                    accept ? $"You accepted {offer.SenderName}'s friendship offer." : $"You declined {offer.SenderName}'s friendship offer.",
                    ChatMessageKind.Notice);
                if (accept)
                {
                    Announcer.Announce($"You are now friends with {offer.SenderName}.", AnnouncementPriority.Polite);
                    // Accepting forms the buddy locally; refresh the People and world roster so an
                    // already-open friends list shows the new resident immediately.
                    await RefreshFriendsAsync(client, _sessionLifetime.Token).ConfigureAwait(true);
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>Asks first when joining costs L$. False when the invitation is not answered and still waits.</summary>
        public async Task<bool> RespondToGroupInvitationAsync(GroupInvitationEvent invitation, bool accept)
        {
            var client = _session.Client;
            if (client is null)
            {
                return false;
            }

            try
            {
                if (accept && invitation.Fee > 0)
                {
                    if (Balance < invitation.Fee)
                    {
                        throw new GroupException("GroupJoinInsufficientFunds");
                    }

                    if (ConfirmAsync is not { } confirm || await confirm($"Pay L${invitation.Fee:N0} to join?", InvitationFeeQuestion(invitation.Fee, Balance)).ConfigureAwait(true) == false)
                    {
                        return false;
                    }
                }

                await client.Groups.RespondToInvitationAsync(invitation, accept, invitation.Fee, _sessionLifetime.Token).ConfigureAwait(true);

                Notifications.RemoveInvitation(invitation);
                AddSystemMessage(accept ? "Group invitation accepted." : "Group invitation declined.", ChatMessageKind.Notice);
                return true;
            }
            catch (Exception exception)
            {
                ReportError(exception);
                return false;
            }
        }

        internal static string InvitationFeeQuestion(int fee, int? balance)
        {
            return balance is { } have ? $"The group charges a fee for joining. You will have L${have - fee:N0} left." : "The group charges a fee for joining.";
        }

        public async Task RespondToCallingCardAsync(CallingCardOfferedEvent offer, bool accept)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                if (accept)
                {
                    var folderId = client.Inventory.GetSkeleton()?.Folders
                        .FirstOrDefault(folder => folder.PreferredType == 2)?.Id;
                    if (folderId is { } destination && offer.SourceRegionHandle != 0)
                    {
                        await client.CallingCards.AcceptAsync(offer.TransactionId, destination, offer.SourceRegionHandle, _sessionLifetime.Token).ConfigureAwait(true);
                    }
                    else
                    {
                        await client.CallingCards.AcceptAsync(offer.TransactionId, _sessionLifetime.Token).ConfigureAwait(true);
                    }
                }
                else if (offer.SourceRegionHandle != 0)
                {
                    await client.CallingCards.DeclineAsync(offer.TransactionId, offer.SourceRegionHandle, _sessionLifetime.Token).ConfigureAwait(true);
                }
                else
                {
                    await client.CallingCards.DeclineAsync(offer.TransactionId, _sessionLifetime.Token).ConfigureAwait(true);
                }

                AddSystemMessage(accept ? "Calling card accepted." : "Calling card declined.", ChatMessageKind.Notice);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task AcceptTeleportOfferAsync(TeleportMessageEvent offer)
        {
            StopResidentPursuitForManualMovement();
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                StatusDetail = "Accepting teleport offer…";
                if (offer.Godlike)
                {
                    await client.Teleport.ToGodlikeLureAsync(offer.TransactionId, _sessionLifetime.Token).ConfigureAwait(true);
                }
                else
                {
                    await client.Teleport.ToLureAsync(offer.TransactionId, _sessionLifetime.Token).ConfigureAwait(true);
                }

                _pendingTeleportOffers.Remove(offer.TransactionId);
                Announcer.Announce("Teleport completed.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task DeclineTeleportOfferAsync(TeleportMessageEvent offer)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Teleport.DeclineOfferAsync(offer.TransactionId, _sessionLifetime.Token).ConfigureAwait(true);
                _pendingTeleportOffers.Remove(offer.TransactionId);
                AddSystemMessage($"Teleport offer from {offer.SenderName} declined.", ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private void HandleScriptDialog(ScriptDialogRequestEvent dialog)
        {
            var request = dialog.Request;
            if (IsFlood(FloodKind.Request, FloodSourceOf(request), request.ObjectName))
            {
                return;
            }

            PruneExpiredScriptPrompts();
            _pendingScriptDialogs[request.Id] = request;
            _recentScriptMenus.Note(request);
            var buttons = string.Join(", ", request.Buttons.Where(button => button != SimMessages.ScriptTextBoxMarker));
            var text = $"Script dialog from \"{request.ObjectName}\" by {request.OwnerFirstName} {request.OwnerLastName}: {request.Message}"
                + (string.IsNullOrEmpty(buttons) ? string.Empty : $" Buttons: {buttons}.");
            AddSystemMessage(text, ChatMessageKind.Notice, overWorld: false);
            ScriptDialogReceived?.Invoke(this, request);
        }

        private void HandleScriptDialogClosed(ScriptDialogRequestClosedEvent closed)
        {
            _pendingScriptDialogs.Remove(closed.RequestId);
            ScriptDialogClosed?.Invoke(this, closed.RequestId);
            if (closed.Code == "Expired")
            {
                AddSystemMessage("A script menu ran out without an answer. Avatar, Recent script menus opens it again.", ChatMessageKind.System);
            }
        }

        /// <summary>Diagnostics only: a made-up object asks for permissions.</summary>
        internal void InjectScriptQuestion(string objectName, string ownerName, ScriptPermissions wanted)
        {
            HandleScriptPermissionRequest(new ScriptPermissionRequestEvent(new ScriptPermissionRequest(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), objectName, ownerName, wanted, Guid.Empty, TrueTime.UtcNow.AddMinutes(5))));
        }

        private void HandleScriptPermissionRequest(ScriptPermissionRequestEvent permission)
        {
            var request = permission.Request;
            if (_session.Client?.Rlv is { } rlv)
            {
                // RLV answers this one itself (@acceptpermission, @denypermission, or nothing left to ask)
                if (rlv.AutomaticScriptPermissionAnswer(request, out _) is not null)
                {
                    return;
                }

                // The dialog shows, and can grant, only what RLV allows
                request = request with { Requested = request.Requested & ~rlv.BlockedScriptPermissions(request) };
            }

            if (IsFlood(FloodKind.Request, request.ObjectId, request.ObjectName))
            {
                return;
            }

            PruneExpiredScriptPrompts();
            request = request with { OwnerName = RlvFilterText(request.OwnerName, filterLocation: false) };
            _pendingScriptPermissions[request.Id] = request;
            var text = $"\"{request.ObjectName}\" owned by {request.OwnerName} requests: {DescribePermissions(request.Requested)}.";
            AddSystemMessage(text, ChatMessageKind.Notice, overWorld: false);
            Announcer.Announce($"A script named {request.ObjectName} requests {DescribePermissions(request.Requested)}.", AnnouncementPriority.Assertive);
            ScriptPermissionReceived?.Invoke(this, request);
        }

        private void HandleScriptPermissionClosed(ScriptPermissionRequestClosedEvent closed)
        {
            _pendingScriptPermissions.Remove(closed.RequestId);
            ScriptPermissionClosed?.Invoke(this, closed.RequestId);
        }

        private void HandleScriptPermissionRevocation(ScriptPermissionRevocationRequestedEvent revocation)
        {
            var text = $"A script revoked {DescribePermissions(revocation.Permissions)} for object {revocation.ObjectId}.";
            AddSystemMessage(text, ChatMessageKind.System);
        }

        private void HandleScriptControls(ScriptControlsChangedEvent controls)
        {
            var grabbed = controls.Changes.Count(change => change.TakeControls);
            var released = controls.Changes.Count - grabbed;
            // The status reflects what is held after this packet (the library's per-control counts), not the
            // packet's own change count.
            var held = AnyScriptControlGrabbed;
            ScriptControlsStatus = held ? "A script holds some of your controls (World > Release keys)." : "No script holds controls.";
            OnPropertyChanged(nameof(ScriptControlsStatus));
            OnPropertyChanged(nameof(AnyScriptControlGrabbed));
            ReleaseKeysCommand.RaiseCanExecuteChanged();
            DiagnosticsHub.Record("script-controls", "Script controls changed.", new { grabbed, released, held });
            if (grabbed > 0 && _settings.AnnounceNotifications)
            {
                Announcer.Announce("A script has taken control of your avatar.", AnnouncementPriority.Polite);
            }
            else if (released > 0 && _settings.AnnounceNotifications)
            {
                Announcer.Announce("A script released avatar controls.", AnnouncementPriority.Polite);
            }
        }

        private async void HandleScriptTeleport(ScriptTeleportRequestedEvent request)
        {
            var client = _session.Client;
            if (client is null || ConfirmAsync is null)
            {
                return;
            }

            try
            {
                var confirmed = await ConfirmAsync(
                    "Teleport request",
                    $"The object \"{request.ObjectName}\" wants to teleport you to {RlvFilterText(request.SimName, filterNames: false)} at {request.Position.X:0}, {request.Position.Y:0}, {request.Position.Z:0}. Teleport?").ConfigureAwait(true);
                if (confirmed == false)
                {
                    AddSystemMessage("Script teleport declined.", ChatMessageKind.System);
                    return;
                }

                StopResidentPursuitForManualMovement();
                var region = await client.Map.GetRegionAsync(request.SimName, _sessionLifetime.Token).ConfigureAwait(true);
                var handle = RegionsClient.HandleFromGlobal(region.X * 256.0, region.Y * 256.0);
                await client.Teleport.ToRegionAsync(handle, request.Position, request.LookAt, _sessionLifetime.Token).ConfigureAwait(true);
                Announcer.Announce($"Teleported to {RlvLocationText(request.SimName)}.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private void HandleLoadUrl(LoadUrlRequestedEvent request)
        {
            if (IsRequestedPageBlocked(request.Url) == true)
            {
                return;
            }

            if (IsFlood(FloodKind.Request, request.OwnerId == Guid.Empty ? request.ObjectId : request.OwnerId, request.ObjectName))
            {
                return;
            }

            var text = $"{request.ObjectName} requests that you open {request.Url}. {request.Message}";
            AddSystemMessage(text, ChatMessageKind.Notice, overWorld: false);
            Announcer.Announce($"{request.ObjectName} requests that you open a web page. {request.Message}", AnnouncementPriority.Polite);
            LoadUrlReceived?.Invoke(this, request);
        }

        // A page on the block list is ignored without a word, so a script cannot nag with it.
        private bool IsRequestedPageBlocked(string url)
        {
            if (LinkSafety.ParseWebAddress(url) is not { } address || EvaluateUrl(address, UrlUse.RequestedPage) != UrlVerdict.Block)
            {
                return false;
            }

            DiagnosticsHub.Record("url-rule", "Requested page ignored by a block rule.", new { url });
            return true;
        }

        private void HandleUrlFloater(UrlFloaterRequestedEvent request)
        {
            if (IsRequestedPageBlocked(request.Url) == true)
            {
                return;
            }

            var text = $"The region requests you open {request.Url}.";
            AddSystemMessage(text, ChatMessageKind.Notice, overWorld: false);
            Announcer.Announce("The region requests that you open a web page.", AnnouncementPriority.Polite);
            UrlFloaterReceived?.Invoke(this, request);
        }

        internal void HandleSimulatorAlert(SimulatorAlertEvent alert)
        {
            if (HandleRegionRestartAlert(alert))
            {
                return;
            }

            if (WorldParcelBanLines.IsEntryRefusedAlert(alert.Message, alert.Information.Select(static info => info.Name)))
            {
                ShowBanLinesForRefusedEntry();
            }

            if (RegionAlertText.RefusedRating(alert) is { } refusedRating)
            {
                _ = OfferRatingChangeAsync(null, refusedRating, canTeleport: false);
                return;
            }

            var isInGroup = alert.Information.Any(info => Guid.TryParse(info.Parameters.GetValueOrDefault("group_id"), out var groupId)
                && Groups.Any(group => group.GroupId == groupId));
            if (RegionAlertText.Read(alert, isInGroup) is not { } text)
            {
                DiagnosticsHub.Record("alert", "Not shown.", new { alert.Message, names = alert.Information.Select(static info => info.Name).ToArray() });
                return;
            }

            // @showloc/@shownames: region, parcel and nearby names inside system alerts (llviewermessage.cpp process_alert_core)
            alert = alert with { Message = RlvFilterText(text) };
            _lastAlert = (text, Stopwatch.GetTimestamp());

            AddSystemMessage(alert.Message, alert.Modal ? ChatMessageKind.Error : ChatMessageKind.Notice);
            Notifications.Add(new NotificationHistoryEntry(
                NotificationHistoryTab.System,
                alert.Modal ? "AlertMessage" : "SystemMessageTip",
                alert.Modal ? "Alert" : "Second Life",
                alert.Message,
                string.Empty,
                TrueTime.UtcNow,
                isCaution: alert.Modal));
            Announcer.Announce(alert.Message, alert.Modal ? AnnouncementPriority.Assertive : AnnouncementPriority.Polite);
            if (alert.Modal)
            {
                // LLToastAlertPanel::setVisible: the modal alert "ding".
                PlayUiSoundEvent(SoundIds.UiAlert, "alert");
                SimulatorAlertReceived?.Invoke(this, alert);
            }
        }

        private void HandleConferenceInvitation(ConferenceInvitationEvent invitation)
        {
            if (ResolveGroupChatInvitation(invitation) is { } group)
            {
                _ = OpenGroupChatFromInvitationAsync(group.GroupId, group.Name, invitation);
                return;
            }

            if (HoldsBack(invitation))
            {
                return;
            }

            // RLV: a conference is not blocked, but its first line from a sender @recvim hides is censored (llimview.cpp)
            if (string.IsNullOrEmpty(invitation.InitialText) == false)
            {
                invitation = invitation with { InitialText = RlvFilterIncomingInstantMessage(invitation.InitialText, invitation.SenderId) };
            }

            var title = ConferenceTitleFor(invitation);
            _conferenceTitles[invitation.ConferenceId] = title;
            var text = $"{invitation.SenderName} invites you to the conference \"{title}\"."
                + (string.IsNullOrWhiteSpace(invitation.InitialText) ? string.Empty : $" {invitation.InitialText}");
            AddSystemMessage(text, ChatMessageKind.Notice, overWorld: false);
            Announcer.Announce(text, AnnouncementPriority.Polite);
            ConferenceInvitationReceived?.Invoke(this, invitation);
        }

        /// <summary>
        /// Group chat sessions arrive through the conference invitation dialog. A session whose id
        /// is a joined group, or whose sender is that group and whose name matches it, belongs to
        /// group chat and is opened automatically instead of showing a conference invitation.
        /// </summary>
        private (Guid GroupId, string Name)? ResolveGroupChatInvitation(ConferenceInvitationEvent invitation)
        {
            var client = _session.Client;
            if (client is null)
            {
                return null;
            }

            if (_groupMap.TryGetValue(invitation.ConferenceId, out var bySession))
            {
                return (bySession.GroupId, bySession.Name);
            }

            var sessionMembership = client.Groups.Memberships
                .FirstOrDefault(membership => membership.GroupId == invitation.ConferenceId);
            if (sessionMembership is not null)
            {
                return (sessionMembership.GroupId, sessionMembership.Name);
            }

            if (client.Names.FindCachedGroupName(invitation.ConferenceId) is { Name.Length: > 0 } cachedGroup)
            {
                return (invitation.ConferenceId, cachedGroup.Name);
            }

            if (_groupMap.TryGetValue(invitation.SenderId, out var bySender)
                && string.IsNullOrWhiteSpace(invitation.SessionName) == false
                && invitation.SessionName.Contains(bySender.Name, StringComparison.CurrentCultureIgnoreCase))
            {
                return (bySender.GroupId, bySender.Name);
            }

            return null;
        }

        private async Task OpenGroupChatFromInvitationAsync(Guid groupId, string groupName, ConferenceInvitationEvent invitation)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            _groupChatSessionIds[invitation.ConferenceId] = groupId;
            var isNewConversation = HasConversation(ConversationKind.Group, groupId) == false;
            // The first line comes with the invitation
            var isHidden = invitation.InitialText is { Length: > 0 } first && IsHiddenChat(first, invitation.SenderName, fromObject: false);
            // The group is joined all the same: the grid asks only once, and its chat may be wanted again later
            var isClosed = isNewConversation && (isHidden || IsGroupQuiet(groupId));
            if (isClosed)
            {
                DiagnosticsHub.Record("group-chat", "Group chat left closed.", new { groupId });
            }
            else
            {
                // The conversation stays in the background: someone may be typing to another one
                _ = GetOrCreateGroupConversation(groupId, select: false, groupName: groupName);
                PlayNewConversationSound(isNewConversation, invitation.InitialText ?? string.Empty);
            }

            if (isClosed == false && isHidden == false && string.IsNullOrWhiteSpace(invitation.InitialText) == false)
            {
                AddMessageTo(
                    GetOrCreateGroupConversation(groupId, select: false, groupName: groupName),
                    string.IsNullOrWhiteSpace(invitation.SenderName) ? groupName : invitation.SenderName,
                    invitation.SenderId,
                    invitation.InitialText,
                    ChatMessageKind.Group,
                    markUnread: true,
                    isOwn: false);
            }

            try
            {
                await client.Groups.StartChatAsync(groupId, _sessionLifetime.Token).ConfigureAwait(true);
                if (client.Groups.GetChatSessionId(groupId) is { } sessionId)
                {
                    _groupChatSessionIds[sessionId] = groupId;
                }
            }
            catch (Exception)
            {
                try
                {
                    await client.Chat.AcceptConferenceAsync(invitation.ConferenceId, _sessionLifetime.Token).ConfigureAwait(true);
                }
                catch (Exception exception)
                {
                    AddSystemMessage($"Could not join group chat {groupName}: {ErrorText.Describe(exception)}", ChatMessageKind.Error);
                    return;
                }
            }

            if (isClosed == false)
            {
                Announcer.Announce($"Group chat for {groupName}.", AnnouncementPriority.Polite);
            }
        }

        private string ConferenceTitleFor(ConferenceInvitationEvent invitation)
        {
            if (!string.IsNullOrWhiteSpace(invitation.SessionName))
            {
                return invitation.SessionName.Trim();
            }

            var sender = DisplayNameFor(invitation.SenderId, invitation.SenderName);
            return string.IsNullOrWhiteSpace(sender)
                ? "Conference"
                : $"Conference with {sender}";
        }

        private static string DescribePermissions(ScriptPermissions permissions)
        {
            if (permissions == ScriptPermissions.None)
            {
                return "no permissions";
            }

            var parts = new List<string>();
            foreach (ScriptPermissions value in Enum.GetValues<ScriptPermissions>())
            {
                if (value == ScriptPermissions.None || (permissions & value) != value)
                {
                    continue;
                }

                parts.Add(value switch
                {
                    ScriptPermissions.DebitMoney => "take money",
                    ScriptPermissions.TakeControls => "take controls",
                    ScriptPermissions.RemapControls => "remap controls",
                    ScriptPermissions.TriggerAnimation => "trigger animations",
                    ScriptPermissions.Attach => "attach items",
                    ScriptPermissions.ReleaseOwnership => "release ownership",
                    ScriptPermissions.ChangeLinks => "change links",
                    ScriptPermissions.AddRemoveJoints => "change joints",
                    ScriptPermissions.ChangePermissions => "change permissions",
                    ScriptPermissions.TrackCamera => "track your camera",
                    ScriptPermissions.ControlCamera => "control your camera",
                    ScriptPermissions.Teleport => "teleport you",
                    ScriptPermissions.OverrideAnimations => "override animations",
                    ScriptPermissions.ForceSit => "force you to sit",
                    ScriptPermissions.UseGameControls => "use game controls",
                    _ => value.ToString(),
                });
            }

            return parts.Count == 0 ? permissions.ToString() : string.Join(", ", parts);
        }
    }
}
