using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class GroupNoticeDetailChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, CancellationToken token)
        {
            GroupMembershipEvent? group = null;
            var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
            while (DateTimeOffset.UtcNow < deadline && group is null)
            {
                group = owner.Groups.Memberships.FirstOrDefault(membership =>
                    membership.Name.Contains("Bad Coders", StringComparison.OrdinalIgnoreCase));
                if (group is null)
                {
                    await Task.Delay(500, token).ConfigureAwait(false);
                }
            }

            if (group is null)
            {
                throw new LiveCheckException("GroupNoticeDetailGroupMissing");
            }

            using var pages = owner.Subscribe<GroupNoticePageEvent>();
            using var details = owner.Subscribe<RequestedGroupNoticeEvent>();
            using var offers = owner.Subscribe<InventoryOfferEvent>();
            await owner.Groups.RequestNoticeHistoryAsync(group.GroupId, token).ConfigureAwait(false);
            var page = await ReadAsync(pages, item => item.GroupId == group.GroupId, TimeSpan.FromSeconds(20), token)
                ?? throw new LiveCheckException("GroupNoticePageNotObserved");
            var notice = page.Notices.OrderByDescending(item => item.SentAt).FirstOrDefault()
                ?? throw new LiveCheckException("GroupNoticePageEmpty");
            await owner.Groups.RequestNoticeAsync(notice.Id, token).ConfigureAwait(false);
            var detail = await ReadAsync(details, item => item.Notice.Subject.Length > 0, TimeSpan.FromSeconds(30), token)
                ?? throw new LiveCheckException("RequestedGroupNoticeNotObserved");
            var offer = await ReadAsync(offers,
                item => item.Source == InventoryOfferSource.GroupNotice,
                TimeSpan.FromSeconds(10), token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "group-notice-detail",
                code = "RequestedNoticeRead",
                noticeId = notice.Id,
                detailGroup = detail.Notice.GroupId,
                subject = detail.Notice.Subject,
                hasAttachment = detail.Notice.HasAttachment,
                textLength = detail.Notice.Text.Length,
                offerArrived = offer is not null,
                offerItem = offer?.ItemId,
                offerText = offer?.Text,
            }));
        }

        private static async Task<T?> ReadAsync<T>(EventSubscription<T> subscription, Predicate<T> match, TimeSpan wait, CancellationToken token)
            where T : ClientEvent
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(wait);
            try
            {
                await foreach (var update in subscription.ReadAllAsync(deadline.Token))
                {
                    if (match(update) == true)
                    {
                        return update;
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
            }

            return default;
        }
    }
}
