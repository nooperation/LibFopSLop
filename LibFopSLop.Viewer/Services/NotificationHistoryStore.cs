using System.Text.Json;
using System.Text.Json.Serialization;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// LLPersistentNotificationStorage (llpersistentnotificationstorage.cpp): the notification well's unanswered rows,
    /// saved per account and restored at the next login. The official file keeps every <c>persist="true"</c>
    /// notification (GroupNotice, JoinGroup, PaymentReceived/Sent, SystemMessage, …), which are exactly the kinds this
    /// well lists; offer toasts are not persistent there or here. The newest <see cref="MaximumNotifications"/> rows are
    /// kept (MaxPersistentNotifications, default 250) and the file is rewritten whenever the well changes.
    /// </summary>
    public static class NotificationHistoryStore
    {
        public const string FileName = "open_notifications.json";

        /// <summary>MaxPersistentNotifications (settings.xml:5220-5230).</summary>
        public const int MaximumNotifications = 250;

        private static readonly JsonSerializerOptions Options = new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
            WriteIndented = false,
            TypeInfoResolver = OwnFileTypes.Resolver,
        };

        /// <summary>Rows newest first, without pending offers, capped at <see cref="MaximumNotifications"/>.</summary>
        public static string Serialize(IEnumerable<NotificationHistoryEntry> newestFirst)
        {
            var rows = new List<StoredNotification>();
            foreach (var entry in newestFirst)
            {
                if (entry.IsOffer || IsTip(entry.NotificationName))
                {
                    continue;
                }

                rows.Add(StoredNotification.From(entry));
                if (rows.Count == MaximumNotifications)
                {
                    break;
                }
            }

            return JsonSerializer.Serialize(new StoredFile { Version = 1, Data = rows }, Options);
        }

        /// <summary>Rows newest first; a damaged file yields none.</summary>
        public static IReadOnlyList<NotificationHistoryEntry> Deserialize(string json)
        {
            StoredFile? file;
            try
            {
                file = JsonSerializer.Deserialize<StoredFile>(json, Options);
            }
            catch (JsonException)
            {
                return [];
            }

            if (file?.Data is not { } data)
            {
                return [];
            }

            var result = new List<NotificationHistoryEntry>(Math.Min(data.Count, MaximumNotifications));
            foreach (var row in data)
            {
                if (row.ToEntry() is { } entry && IsTip(entry.NotificationName) == false)
                {
                    result.Add(entry);
                    if (result.Count == MaximumNotifications)
                    {
                        break;
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// The complexity notices: tips without <c>persist</c> upstream, each replacing the one before. Kept, every login
        /// left a few more of them in the list (117 rows on a much used account).
        /// </summary>
        private static bool IsTip(string name)
        {
            return name.StartsWith("AgentComplexity", StringComparison.Ordinal)
                || string.Equals(name, "HUDComplexityWarning", StringComparison.Ordinal);
        }

        internal sealed class StoredFile
        {
            public int Version { get; set; }

            public List<StoredNotification>? Data { get; set; }
        }

        internal sealed class StoredNotification
        {
            public NotificationHistoryTab Tab { get; set; }
            public string? Name { get; set; }
            public string? Title { get; set; }
            public string? Message { get; set; }
            public string? Sender { get; set; }
            public DateTimeOffset Time { get; set; }
            public bool Caution { get; set; }
            public Guid GroupId { get; set; }
            public string? GroupName { get; set; }
            public Guid PartyId { get; set; }
            public bool PartyIsGroup { get; set; }
            public StoredInvitation? Invitation { get; set; }
            public StoredNotice? Notice { get; set; }
            public bool AttachmentTaken { get; set; }
            public bool Unread { get; set; }

            public static StoredNotification From(NotificationHistoryEntry entry) => new()
            {
                Tab = entry.Tab,
                Name = entry.NotificationName,
                Title = entry.Title,
                Message = entry.Message,
                Sender = entry.Sender,
                Time = entry.ReceivedAt,
                Caution = entry.IsCaution,
                GroupId = entry.GroupId,
                GroupName = entry.GroupName,
                PartyId = entry.PartyId,
                PartyIsGroup = entry.PartyIsGroup,
                Invitation = entry.Invitation is { } invitation ? StoredInvitation.From(invitation) : null,
                Notice = entry.Notice is { } notice ? StoredNotice.From(notice) : null,
                AttachmentTaken = entry.Notice is { AttachmentTransactionId: var transaction } && transaction != Guid.Empty && entry.HasAttachment == false,
                Unread = entry.IsUnread,
            };

            public NotificationHistoryEntry? ToEntry()
            {
                if (Enum.IsDefined(Tab) == false || string.IsNullOrEmpty(Name))
                {
                    return null;
                }

                var entry = new NotificationHistoryEntry(Tab, Name, Title ?? string.Empty, Message ?? string.Empty, Sender ?? string.Empty, Time, Caution)
                {
                    GroupId = GroupId,
                    GroupName = GroupName ?? string.Empty,
                    PartyId = PartyId,
                    PartyIsGroup = PartyIsGroup,
                    Invitation = Invitation?.ToEvent(),
                    Notice = Notice?.ToEvent(),
                    IsRestored = true,
                    IsUnread = Unread,
                };
                if (AttachmentTaken)
                {
                    entry.MarkAttachmentTaken();
                }

                return entry;
            }
        }

        internal sealed class StoredInvitation
        {
            public Guid GroupId { get; set; }
            public Guid InvitationId { get; set; }
            public Guid RoleId { get; set; }
            public string? SenderName { get; set; }
            public string? Text { get; set; }
            public int Fee { get; set; }
            public Guid PendingId { get; set; }
            public bool IsOffline { get; set; }

            public static StoredInvitation From(GroupInvitationEvent invitation) => new()
            {
                GroupId = invitation.GroupId,
                InvitationId = invitation.InvitationId,
                RoleId = invitation.RoleId,
                SenderName = invitation.SenderName,
                Text = invitation.Text,
                Fee = invitation.Fee,
                PendingId = invitation.PendingId,
                IsOffline = invitation.IsOffline,
            };

            public GroupInvitationEvent ToEvent() => new(GroupId, InvitationId, RoleId, SenderName ?? string.Empty, Text ?? string.Empty, Fee)
            {
                PendingId = PendingId,
                IsOffline = IsOffline,
            };
        }

        internal sealed class StoredNotice
        {
            public Guid GroupId { get; set; }
            public string? SenderName { get; set; }
            public string? Subject { get; set; }
            public string? Text { get; set; }
            public bool HasAttachment { get; set; }
            public Guid AttachmentTransactionId { get; set; }
            public int AttachmentAssetType { get; set; }
            public string? AttachmentName { get; set; }

            public static StoredNotice From(GroupNoticeEvent notice) => new()
            {
                GroupId = notice.GroupId,
                SenderName = notice.SenderName,
                Subject = notice.Subject,
                Text = notice.Text,
                HasAttachment = notice.HasAttachment,
                AttachmentTransactionId = notice.AttachmentTransactionId,
                AttachmentAssetType = notice.AttachmentAssetType,
                AttachmentName = notice.AttachmentName,
            };

            public GroupNoticeEvent ToEvent() => new(GroupId, SenderName ?? string.Empty, Subject ?? string.Empty, Text ?? string.Empty, HasAttachment)
            {
                AttachmentTransactionId = AttachmentTransactionId,
                AttachmentAssetType = AttachmentAssetType,
                AttachmentName = AttachmentName ?? string.Empty,
            };
        }
    }
}
