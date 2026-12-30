using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The notices a group sent lately, asked for and waited for in one go.</summary>
    public sealed partial class MainViewModel
    {
        private static readonly TimeSpan s_longestNoticeAnswer = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan s_betweenNoticePages = TimeSpan.FromMilliseconds(600);

        /// <summary>A notice has come in; its row is in the list already.</summary>
        public event EventHandler<NotificationHistoryEntry>? GroupNoticeReceived;

        /// <summary>The newest first; null when the grid does not answer, as for a member who may not see them.</summary>
        public async Task<IReadOnlyList<GroupNoticeSummary>?> ReadGroupNoticesAsync(Guid groupId, CancellationToken token)
        {
            if (Client is not { } client)
            {
                return null;
            }

            var found = new Dictionary<Guid, GroupNoticeSummary>();
            var answered = new TaskCompletionSource();
            var last = DateTimeOffset.MinValue;
            GroupNoticesUpdated += OnPage;
            try
            {
                await client.Groups.RequestNoticeHistoryAsync(groupId, token).ConfigureAwait(true);
                if (await Task.WhenAny(answered.Task, Task.Delay(s_longestNoticeAnswer, token)).ConfigureAwait(true) != answered.Task)
                {
                    token.ThrowIfCancellationRequested();
                    return null;
                }

                // No page says that it is the last one
                while (TrueTime.UtcNow - last < s_betweenNoticePages)
                {
                    await Task.Delay(s_betweenNoticePages, token).ConfigureAwait(true);
                }
            }
            finally
            {
                GroupNoticesUpdated -= OnPage;
            }

            return [.. found.Values.OrderByDescending(static notice => notice.SentAt)];

            void OnPage(object? sender, GroupNoticesPayload page)
            {
                if (page.GroupId != groupId)
                {
                    return;
                }

                last = TrueTime.UtcNow;
                foreach (var notice in page.Notices.Where(static notice => notice.Id != Guid.Empty))
                {
                    found[notice.Id] = notice;
                }

                answered.TrySetResult();
            }
        }

        /// <summary>The text and the item of one of them; null when the grid does not answer.</summary>
        public async Task<GroupNoticeEvent?> ReadGroupNoticeAsync(GroupNoticeSummary summary, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(summary);
            if (Client is not { } client)
            {
                return null;
            }

            var answered = new TaskCompletionSource<GroupNoticeEvent>();
            GroupNoticeDetailReceived += OnDetail;
            try
            {
                await client.Groups.RequestNoticeAsync(summary.Id, token).ConfigureAwait(true);
                var isAnswered = await Task.WhenAny(answered.Task, Task.Delay(s_longestNoticeAnswer, token)).ConfigureAwait(true) == answered.Task;
                token.ThrowIfCancellationRequested();
                return isAnswered ? await answered.Task.ConfigureAwait(true) : null;
            }
            finally
            {
                GroupNoticeDetailReceived -= OnDetail;
            }

            void OnDetail(object? sender, GroupNoticeEvent notice)
            {
                // The answer names no notice, only its subject (see GroupWindowViewModel)
                if (string.Equals(notice.Subject, summary.Subject, StringComparison.Ordinal))
                {
                    answered.TrySetResult(notice);
                }
            }
        }

        /// <summary>Takes the item that came with a notice, for a reader who has just asked for it.</summary>
        public Task TakeNoticeItemAsync(GroupNoticeEvent notice, bool open) =>
            NoticeItemOffer(notice) is { } offer ? RespondToInventoryOfferAsync(offer, accept: true, open) : Task.CompletedTask;

        private static InventoryOfferEvent? NoticeItemOffer(GroupNoticeEvent notice) => notice.AttachmentTransactionId == Guid.Empty
            ? null
            : new InventoryOfferEvent(
                Guid.Empty,
                notice.SenderName,
                notice.AttachmentTransactionId,
                InventoryOfferSource.GroupNotice,
                notice.AttachmentAssetType,
                null,
                string.IsNullOrWhiteSpace(notice.AttachmentName) ? notice.Subject : notice.AttachmentName);

        /// <summary>The grid may name the sender of an older notice by the id alone.</summary>
        private async Task PassNoticeOnAsync(GroupNoticeEvent notice)
        {
            if (Guid.TryParse(notice.SenderName, out var senderId) && Client is { } client)
            {
                var name = string.Empty;
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(SessionToken);
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    name = (await client.Names.ResolveAgentNameAsync(senderId, timeout.Token).ConfigureAwait(true)).FullName;
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // The text is of use without it
                }

                notice = notice with { SenderName = string.IsNullOrWhiteSpace(name) ? "a member of the group" : name };
            }

            GroupNoticeDetailReceived?.Invoke(this, notice);
        }

        /// <summary>Diagnostics only: a made-up notice, as if a group had sent it.</summary>
        internal void InjectGroupNotice(Guid groupId, string sender, string subject, string text) =>
            HandleGroupNotice(new GroupNoticeEvent(groupId, sender, subject, text, false));
    }
}
