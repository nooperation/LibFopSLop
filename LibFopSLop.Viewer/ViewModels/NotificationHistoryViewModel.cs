using System.Collections.ObjectModel;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The four lists of LLFloaterNotificationsTabbed, in tab order.</summary>
    public enum NotificationHistoryTab
    {
        System,
        Transactions,
        GroupInvitations,
        GroupNotices,
    }

    /// <summary>One LLNotificationListItem: title, sender, time and the message shown when expanded.</summary>
    public sealed class NotificationHistoryEntry : ObservableObject
    {
        private bool _isExpanded;

        public NotificationHistoryEntry(
            NotificationHistoryTab tab,
            string notificationName,
            string title,
            string message,
            string sender,
            DateTimeOffset receivedAt,
            bool isCaution = false)
        {
            Tab = tab;
            NotificationName = notificationName;
            Title = title;
            Message = message;
            _sender = sender;
            ReceivedAt = receivedAt;
            IsCaution = isCaution;
        }

        public Guid Id { get; } = Guid.NewGuid();

        public NotificationHistoryTab Tab { get; }

        /// <summary>The official notification name (PaymentReceived, JoinGroup, GroupNotice, …).</summary>
        public string NotificationName { get; }

        public string Title { get; }

        public string Message { get; }

        private string _sender;

        /// <summary>Updated when an asynchronous name lookup finishes (LLGroupNotificationListItem::setGroupName).</summary>
        public string Sender
        {
            get => _sender;
            set
            {
                if (SetProperty(ref _sender, value))
                {
                    OnPropertyChanged(nameof(HasSender));
                }
            }
        }

        public bool HasSender => string.IsNullOrWhiteSpace(Sender) == false;

        public DateTimeOffset ReceivedAt { get; }

        /// <summary>LLNotificationListItem time box: local time, with the date when not today.</summary>
        public string TimeText => ReceivedAt.ToLocalTime().Date == TrueTime.Now.Date
            ? ReceivedAt.ToLocalTime().ToString("t", global::System.Globalization.CultureInfo.CurrentCulture)
            : ReceivedAt.ToLocalTime().ToString("g", global::System.Globalization.CultureInfo.CurrentCulture);

        /// <summary>LLSystemNotificationListItem: high-priority notifications draw in the caution colour.</summary>
        public bool IsCaution { get; }

        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (SetProperty(ref _isExpanded, value) && value)
                {
                    IsUnread = false;
                }
            }
        }

        /// <summary>A group notice nobody has opened yet.</summary>
        public bool IsUnread { get; internal set; }

        public GroupInvitationEvent? Invitation { get; init; }

        public GroupNoticeEvent? Notice { get; init; }

        public Guid GroupId { get; init; }

        public string GroupName { get; set; } = string.Empty;

        /// <summary>The other party of a payment (the avatar icon of LLTransactionNotificationListItem).</summary>
        public Guid PartyId { get; init; }

        public bool PartyIsGroup { get; init; }

        public bool IsInvitation => Invitation is not null;

        /// <summary>Restored from the previous session's open notifications (not counted by the startup toast).</summary>
        public bool IsRestored { get; init; }

        /// <summary>An unanswered offer whose toast was closed; Accept/Decline/Block answer it here.</summary>
        public PendingOffer? Offer { get; init; }

        public bool IsOffer => Offer is not null;

        public bool CanAcceptOffer => Offer is { ShowAccept: true };

        public bool CanDeclineOffer => Offer is { ShowDecline: true };

        public bool CanBlockOffer => Offer is { ShowBlock: true };

        public bool CanOpenOffer => Offer is { OpenLabel: not null };

        public string OfferOpenLabel => Offer?.OpenLabel ?? string.Empty;

        public string OfferAcceptLabel => Offer?.AcceptLabel ?? string.Empty;

        public string OfferDeclineLabel => Offer?.DeclineLabel ?? string.Empty;

        /// <summary>Paid invitations cannot be joined from this viewer (it never spends L$ on the reader's behalf).</summary>
        public bool CanJoin => Invitation is { Fee: <= 0 };

        public string FeeText => Invitation is { Fee: > 0 } invitation
            ? $"Joining costs L${invitation.Fee}; join from the official viewer to pay."
            : Invitation is null ? string.Empty : "Joining is free.";

        public bool HasGroup => GroupId != Guid.Empty;

        public bool HasParty => PartyId != Guid.Empty;

        private bool _attachmentTaken;

        /// <summary>LLGroupNoticeNotificationListItem: the attachment can be saved once.</summary>
        public bool HasAttachment => Notice is { AttachmentTransactionId: var transaction } && transaction != Guid.Empty && _attachmentTaken == false;

        public string AttachmentName => Notice is { } notice
            ? string.IsNullOrWhiteSpace(notice.AttachmentName) ? notice.Subject : notice.AttachmentName
            : string.Empty;

        internal void MarkAttachmentTaken()
        {
            _attachmentTaken = true;
            OnPropertyChanged(nameof(HasAttachment));
        }
    }

    /// <summary>
    /// LLFloaterNotificationsTabbed: System, Transactions, Invitations and Group lists with counts, Delete all and
    /// Collapse all on the current tab. The lists hold notifications that have not been dealt with, including the
    /// previous session's (NotificationHistoryStore) and offers whose toast was closed unanswered; answering an
    /// invitation or offer (here or in its toast) removes it, as Join/Decline do there.
    /// </summary>
    public sealed class NotificationHistoryViewModel : ObservableObject
    {
        /// <summary>Per-list cap; the official lists are unbounded but a long session should not grow without limit.</summary>
        public const int MaximumPerTab = 200;

        private readonly MainViewModel _owner;
        private int _selectedTabIndex;

        public NotificationHistoryViewModel(MainViewModel owner)
        {
            _owner = owner;
            DeleteAllCommand = new RelayCommand(DeleteAllOnCurrentTab, () => CurrentList.Count > 0);
            CollapseAllCommand = new RelayCommand(CollapseAllOnCurrentTab, () => CurrentList.Count > 0);
            RemoveCommand = new RelayCommand<NotificationHistoryEntry>(entry => Remove(entry));
            ToggleCommand = new RelayCommand<NotificationHistoryEntry>(entry =>
            {
                if (entry is not null)
                {
                    entry.IsExpanded = entry.IsExpanded == false;
                }
            });
            JoinCommand = new AsyncRelayCommand<NotificationHistoryEntry>(entry => RespondAsync(entry, true), entry => entry is { CanJoin: true });
            DeclineCommand = new AsyncRelayCommand<NotificationHistoryEntry>(entry => RespondAsync(entry, false), entry => entry is { IsInvitation: true });
            GroupInfoCommand = new RelayCommand<NotificationHistoryEntry>(entry =>
            {
                if (entry is { HasGroup: true })
                {
                    _owner.RequestGroupInfo(entry.GroupId, entry.GroupName);
                }
            });
            PartyProfileCommand = new RelayCommand<NotificationHistoryEntry>(entry =>
            {
                if (entry is { HasParty: true })
                {
                    if (entry.PartyIsGroup)
                    {
                        _owner.RequestGroupInfo(entry.PartyId, entry.Sender);
                    }
                    else
                    {
                        _owner.RequestResidentProfile(entry.PartyId, entry.Sender);
                    }
                }
            });
            SaveAttachmentCommand = new RelayCommand<NotificationHistoryEntry>(entry => SaveAttachment(entry));
            AcceptOfferCommand = new AsyncRelayCommand<NotificationHistoryEntry>(entry => RespondToOfferAsync(entry, OfferChoice.Accept), entry => entry is { CanAcceptOffer: true });
            OpenOfferCommand = new AsyncRelayCommand<NotificationHistoryEntry>(entry => RespondToOfferAsync(entry, OfferChoice.AcceptAndOpen), entry => entry is { CanOpenOffer: true });
            DeclineOfferCommand = new AsyncRelayCommand<NotificationHistoryEntry>(entry => RespondToOfferAsync(entry, OfferChoice.Decline), entry => entry is { CanDeclineOffer: true });
            BlockOfferCommand = new AsyncRelayCommand<NotificationHistoryEntry>(entry => RespondToOfferAsync(entry, OfferChoice.Block), entry => entry is { CanBlockOffer: true });
            foreach (var list in new[] { System, Transactions, GroupInvitations, GroupNotices })
            {
                list.CollectionChanged += (_, _) => OnCountsChanged();
            }
        }

        public ObservableCollection<NotificationHistoryEntry> System { get; } = [];

        public ObservableCollection<NotificationHistoryEntry> Transactions { get; } = [];

        public ObservableCollection<NotificationHistoryEntry> GroupInvitations { get; } = [];

        public ObservableCollection<NotificationHistoryEntry> GroupNotices { get; } = [];

        public string SystemTitle => $"System ({System.Count})";

        public string TransactionsTitle => $"Transactions ({Transactions.Count})";

        public string GroupInvitationsTitle => $"Invitations ({GroupInvitations.Count})";

        public string GroupNoticesTitle => $"Group ({GroupNotices.Count})";

        public int TotalCount => System.Count + Transactions.Count + GroupInvitations.Count + GroupNotices.Count;

        /// <summary>The toolbar's system well chiclet (LLSysWellChiclet): an envelope with the waiting count.</summary>
        public string ChicletText => TotalCount == 0 ? "✉" : TotalCount > 99 ? "✉ 99+" : $"✉ {TotalCount}";

        public string ChicletAccessibleName => TotalCount == 0
            ? "Notifications, none waiting"
            : $"Notifications, {TotalCount} waiting";

        /// <summary>Raised when a list or a row's saved state changes, for the persistent store.</summary>
        public event EventHandler? Changed;

        /// <summary>Every row, newest first across the four lists (the persistent file's order).</summary>
        public IEnumerable<NotificationHistoryEntry> AllNewestFirst() => System
            .Concat(Transactions)
            .Concat(GroupInvitations)
            .Concat(GroupNotices)
            .OrderByDescending(entry => entry.ReceivedAt);

        /// <summary>Appends the previous session's rows (newest first) after this session's newer ones.</summary>
        public void AddRestored(IReadOnlyList<NotificationHistoryEntry> newestFirst)
        {
            foreach (var entry in newestFirst)
            {
                var list = ListFor(entry.Tab);
                if (list.Count < MaximumPerTab)
                {
                    list.Add(entry);
                }
            }
        }

        public int UnreadNotices => GroupNotices.Count(static entry => entry.IsUnread);

        /// <summary>One notice, or all of them.</summary>
        public void MarkNoticesRead(NotificationHistoryEntry? only = null)
        {
            var unread = GroupNotices.Where(entry => entry.IsUnread && (only is null || entry == only)).ToArray();
            if (unread.Length == 0)
            {
                return;
            }

            foreach (var entry in unread)
            {
                entry.IsUnread = false;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }

        public string MenuTitle => TotalCount == 0 ? "Noti_fications" : $"Noti_fications ({TotalCount})";

        public int SelectedTabIndex
        {
            get => _selectedTabIndex;
            set
            {
                if (SetProperty(ref _selectedTabIndex, Math.Clamp(value, 0, 3)))
                {
                    DeleteAllCommand.RaiseCanExecuteChanged();
                    CollapseAllCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public RelayCommand DeleteAllCommand { get; }

        public RelayCommand CollapseAllCommand { get; }

        public RelayCommand<NotificationHistoryEntry> RemoveCommand { get; }

        public RelayCommand<NotificationHistoryEntry> ToggleCommand { get; }

        public AsyncRelayCommand<NotificationHistoryEntry> JoinCommand { get; }

        public AsyncRelayCommand<NotificationHistoryEntry> DeclineCommand { get; }

        public RelayCommand<NotificationHistoryEntry> GroupInfoCommand { get; }

        public RelayCommand<NotificationHistoryEntry> PartyProfileCommand { get; }

        public RelayCommand<NotificationHistoryEntry> SaveAttachmentCommand { get; }

        public AsyncRelayCommand<NotificationHistoryEntry> AcceptOfferCommand { get; }

        public AsyncRelayCommand<NotificationHistoryEntry> OpenOfferCommand { get; }

        public AsyncRelayCommand<NotificationHistoryEntry> DeclineOfferCommand { get; }

        public AsyncRelayCommand<NotificationHistoryEntry> BlockOfferCommand { get; }

        /// <summary>
        /// Stores an unanswered offer whose toast was closed (LLScreenChannel::storeToast). Answering it anywhere removes
        /// the row.
        /// </summary>
        public NotificationHistoryEntry? AddPendingOffer(PendingOffer offer)
        {
            if (offer.IsAnswered)
            {
                return null;
            }

            var message = string.IsNullOrWhiteSpace(offer.Detail) ? offer.Message : $"{offer.Message}\n\n{offer.Detail}";
            var entry = new NotificationHistoryEntry(NotificationHistoryTab.System, offer.NotificationName, offer.Heading, message, offer.Title, offer.ReceivedAt)
            {
                Offer = offer,
            };
            offer.Answered += (_, _) => System.Remove(entry);
            Add(entry);
            return entry;
        }

        public ObservableCollection<NotificationHistoryEntry> ListFor(NotificationHistoryTab tab) => tab switch
        {
            NotificationHistoryTab.Transactions => Transactions,
            NotificationHistoryTab.GroupInvitations => GroupInvitations,
            NotificationHistoryTab.GroupNotices => GroupNotices,
            _ => System,
        };

        private ObservableCollection<NotificationHistoryEntry> CurrentList => ListFor((NotificationHistoryTab)_selectedTabIndex);

        /// <summary>Newest first; the oldest row drops once a list reaches <see cref="MaximumPerTab"/>.</summary>
        public void Add(NotificationHistoryEntry entry)
        {
            var list = ListFor(entry.Tab);
            list.Insert(0, entry);
            while (list.Count > MaximumPerTab)
            {
                list.RemoveAt(list.Count - 1);
            }
        }

        public bool Remove(NotificationHistoryEntry? entry)
        {
            if (entry?.Offer is { IsAnswered: false } offer && offer.ShowDecline)
            {
                // Deleting an unanswered offer discards it; nothing else can answer it afterwards.
                _ = offer.RespondAsync(OfferChoice.Decline);
            }

            return entry is not null && ListFor(entry.Tab).Remove(entry);
        }

        /// <summary>Removes every row of one notification, for a notice whose newer value replaces the older ones.</summary>
        public void RemoveNamed(NotificationHistoryTab tab, string notificationName)
        {
            var list = ListFor(tab);
            for (var index = list.Count - 1; index >= 0; index--)
            {
                if (string.Equals(list[index].NotificationName, notificationName, StringComparison.Ordinal) == true)
                {
                    list.RemoveAt(index);
                }
            }
        }

        /// <summary>An invitation answered anywhere leaves the Invitations list.</summary>
        public void RemoveInvitation(GroupInvitationEvent invitation)
        {
            for (var index = GroupInvitations.Count - 1; index >= 0; index--)
            {
                if (GroupInvitations[index].Invitation is { } pending
                    && pending.GroupId == invitation.GroupId
                    && pending.InvitationId == invitation.InvitationId)
                {
                    GroupInvitations.RemoveAt(index);
                }
            }
        }

        public bool IsInvitationPending(GroupInvitationEvent invitation)
        {
            return GroupInvitations.Any(entry => entry.Invitation is { } pending
                && pending.GroupId == invitation.GroupId
                && pending.InvitationId == invitation.InvitationId);
        }

        public void Clear()
        {
            System.Clear();
            Transactions.Clear();
            GroupInvitations.Clear();
            GroupNotices.Clear();
        }

        public void DeleteAllOnCurrentTab()
        {
            var list = CurrentList;
            for (var index = list.Count - 1; index >= 0; index--)
            {
                Remove(list[index]);
            }
        }

        public void CollapseAllOnCurrentTab()
        {
            foreach (var entry in CurrentList)
            {
                entry.IsExpanded = false;
            }
        }

        private async Task RespondAsync(NotificationHistoryEntry? entry, bool accept)
        {
            if (entry?.Invitation is not { } invitation || (accept && entry.CanJoin == false))
            {
                return;
            }

            await _owner.RespondToGroupInvitationAsync(invitation, accept).ConfigureAwait(true);
        }

        private static async Task RespondToOfferAsync(NotificationHistoryEntry? entry, OfferChoice choice)
        {
            if (entry?.Offer is { } offer)
            {
                await offer.RespondAsync(choice).ConfigureAwait(true);
            }
        }

        private void SaveAttachment(NotificationHistoryEntry? entry)
        {
            if (entry is not { HasAttachment: true, Notice: { } notice })
            {
                return;
            }

            NoteAttachmentTaken(entry);
            _owner.RequestGroupNoticeAttachmentOffer(notice);
        }

        /// <summary>It can be taken once.</summary>
        public void NoteAttachmentTaken(NotificationHistoryEntry entry)
        {
            entry.MarkAttachmentTaken();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private void OnCountsChanged()
        {
            OnPropertyChanged(nameof(SystemTitle));
            OnPropertyChanged(nameof(TransactionsTitle));
            OnPropertyChanged(nameof(GroupInvitationsTitle));
            OnPropertyChanged(nameof(GroupNoticesTitle));
            OnPropertyChanged(nameof(TotalCount));
            OnPropertyChanged(nameof(MenuTitle));
            OnPropertyChanged(nameof(ChicletText));
            OnPropertyChanged(nameof(ChicletAccessibleName));
            Changed?.Invoke(this, EventArgs.Empty);
            DeleteAllCommand.RaiseCanExecuteChanged();
            CollapseAllCommand.RaiseCanExecuteChanged();
        }

        /// <summary>
        /// process_money_balance_reply_extended (llviewermessage.cpp:4659-4800): the PaymentSent / PaymentFailure /
        /// PaymentReceived message, or null for a pure balance update (no source and no destination) and for a payment of nothing.
        /// </summary>
        public static (string NotificationName, string Message, Guid PartyId, bool PartyIsGroup)? DescribePayment(
            MoneyTransaction transaction,
            bool success,
            Guid selfId,
            string partyName,
            bool sourceMuted)
        {
            if (transaction.SourceId == Guid.Empty && transaction.DestinationId == Guid.Empty)
            {
                return null;
            }

            var reason = ReasonFromTransactionType(transaction.Type, transaction.ItemDescription);
            if (transaction.Amount == 0 && success && reason.Length == 0)
            {
                // The grid books giving someone an item as a payment of L$0
                return null;
            }

            var amount = transaction.Amount.ToString(global::System.Globalization.CultureInfo.InvariantCulture);
            var gift = transaction.Type == TransactionGift;
            if (transaction.SourceId == selfId)
            {
                var hasDestination = transaction.DestinationId != Guid.Empty;
                var verb = success ? "You paid" : "You failed to pay";
                string message;
                if (reason.Length > 0)
                {
                    message = hasDestination
                        ? gift ? $"{verb} {partyName} L${amount}: {reason}" : $"{verb} {partyName} L${amount} {reason}."
                        : $"{verb} L${amount} {reason}.";
                }
                else
                {
                    message = hasDestination ? $"{verb} {partyName} L${amount}." : $"{verb} L${amount}.";
                }

                return (success ? "PaymentSent" : "PaymentFailure", message, transaction.DestinationId, transaction.DestinationIsGroup);
            }

            var received = reason.Length > 0 && sourceMuted == false
                ? gift ? $"{partyName} paid you L${amount}: {reason}" : $"{partyName} paid you L${amount} {reason}."
                : $"{partyName} paid you L${amount}.";
            return ("PaymentReceived", received, transaction.SourceId, transaction.SourceIsGroup);
        }

        private const int TransactionGift = 5001;

        /// <summary>reason_from_transaction_type (llviewermessage.cpp:4581-4632) with the strings.xml wording.</summary>
        public static string ReasonFromTransactionType(int transactionType, string itemDescription) => transactionType switch
        {
            5000 => $"for {itemDescription}",
            5002 => "for a parcel of land",
            5006 => "for a land access pass",
            6001 => "for deeding land",
            1002 => "to create a group",
            1004 => "to join a group",
            1101 => "to upload",
            1103 => "to publish a classified ad",
            // The simulator sends "Payment" when the payer typed no description.
            TransactionGift => string.Equals(itemDescription, "Payment", StringComparison.Ordinal) ? string.Empty : itemDescription,
            _ => string.Empty,
        };
    }
}
