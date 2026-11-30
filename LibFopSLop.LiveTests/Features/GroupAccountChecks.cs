using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class GroupAccountChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, EventSubscription<GroupMembershipEvent> memberships, CancellationToken token)
        {
            var group = await FindBadCodersGroupAsync(memberships, token);
            var summary = await owner.Groups.GetAccountSummaryAsync(group.GroupId, 7, 0, token);
            var details = await owner.Groups.GetAccountDetailsAsync(group.GroupId, 7, 0, token);
            var transactions = await owner.Groups.GetAccountTransactionsAsync(group.GroupId, 7, 0, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "group-account",
                code = "AccountSummaryDetailsAndTransactionsRead",
                group = group.GroupId,
                groupName = group.Name,
                startDate = summary.StartDate,
                balance = summary.Balance,
                totalCredits = summary.TotalCredits,
                totalDebits = summary.TotalDebits,
                nonExemptMembers = summary.NonExemptMembers,
                lastTaxDate = summary.LastTaxDate,
                taxDate = summary.TaxDate,
                detailStartDate = details.StartDate,
                transactionStartDate = transactions.StartDate,
                detailRows = details.Rows.Count,
                detailTotal = details.Total,
                transactionRows = transactions.Rows.Count,
                intervalDays = summary.IntervalDays,
                currentInterval = summary.CurrentInterval,
                groupPowers = group.GroupPowers,
            }));

            // AgentGroupDataUpdate GroupPowers arrives as LLSD binary; a zero here is a decode failure.
            if (group.GroupPowers == 0)
            {
                throw new LiveCheckException("GroupMembershipPowersNotDecoded");
            }

            if (summary.GroupId != group.GroupId || summary.IntervalDays != 7 || summary.CurrentInterval != 0)
            {
                throw new LiveCheckException("GroupAccountSummaryDidNotEchoTheRequest");
            }

            if (summary.StartDate.Length == 0)
            {
                throw new LiveCheckException("GroupAccountSummaryHasNoStartDate");
            }

            if (details.Rows.Any(row => row.Amount == 0))
            {
                throw new LiveCheckException("GroupAccountDetailsKeptAZeroRow");
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "group-members", code = "LegacyRosterRequested" }));
            var legacyMembers = await owner.Groups.GetMembersLegacyAsync(group.GroupId, token);
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "group-members", code = "LegacyRosterRead", rows = legacyMembers.Count }));
            var capabilityMembers = await owner.Groups.GetMembersAsync(group.GroupId, "name", false, token);
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "group-members", code = "CapabilityRosterRead", rows = capabilityMembers.Count }));
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "group-members",
                code = "RosterReadFromUdpAndCapability",
                legacyMembers = legacyMembers.Count,
                capabilityMembers = capabilityMembers.Count,
                legacyTitles = legacyMembers.Count(member => member.Title.Length > 0),
                legacyIncludesOwner = legacyMembers.Any(member => member.AgentId == owner.Avatar.Id),
                capabilityTitles = capabilityMembers.Count(member => member.Title.Length > 0),
                capabilityOwners = capabilityMembers.Count(member => member.IsOwner),
                capabilityPowers = capabilityMembers.Count(member => member.Powers != 0),
                capabilityContributions = capabilityMembers.Count(member => member.Contribution != 0),
                capabilityOnlineStatuses = capabilityMembers.Count(member => member.OnlineStatus.Length > 0),
            }));

            if (capabilityMembers.Any(member => member.AgentId == owner.Avatar.Id) == false)
            {
                throw new LiveCheckException("CapabilityGroupRosterDidNotListTheResident");
            }

            var bans = await owner.Groups.GetBanListAsync(group.GroupId, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "group-bans",
                code = "BanListRead",
                entries = bans.Count,
                withDates = bans.Count(ban => ban.BanDate.HasValue),
            }));

            // Read-only notice history probe: a stored notice answer uses the aux_id form (group id in the IM
            // transaction id and the item description in the pipe-delimited bucket).
            using var noticePages = owner.Subscribe<GroupNoticePageEvent>();
            using var requestedNotices = owner.Subscribe<RequestedGroupNoticeEvent>();
            var page = await ReadNoticePageAsync(noticePages, group.GroupId, token);
            if (page is null)
            {
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "group-notice", code = "NoticeHistoryNotObserved" }));
            }
            else if (page.Notices.Count == 0)
            {
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "group-notice", code = "NoticeHistoryEmpty" }));
            }
            else
            {
                var target = page.Notices[0];
                await owner.Groups.RequestNoticeAsync(target.Id, token);
                var requested = await ReadRequestedNoticeAsync(requestedNotices, group.GroupId, token)
                    ?? throw new LiveCheckException("GroupNoticeRequestNotAnswered");
                if (requested.Notice.Subject.Length == 0)
                {
                    throw new LiveCheckException("RequestedGroupNoticeHasNoSubject");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "group-notice",
                    code = "RequestedGroupNoticeObserved",
                    group = group.GroupId,
                    noticeId = target.Id,
                    hasAttachment = requested.Notice.HasAttachment,
                    subjectLength = requested.Notice.Subject.Length,
                }));
            }

            var observerProfile = await observer.Avatar.GetProfileAsync(owner.Avatar.Id, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "group-account",
                code = "PeerProfileStillReadable",
                groups = observerProfile.Groups?.Count ?? 0,
            }));
        }

        private static async Task<GroupNoticePageEvent?> ReadNoticePageAsync(EventSubscription<GroupNoticePageEvent> pages,
            Guid group, CancellationToken token)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                await using var reader = pages.ReadAllAsync(deadline.Token).GetAsyncEnumerator(deadline.Token);
                while (await reader.MoveNextAsync())
                {
                    if (reader.Current.GroupId == group)
                    {
                        return reader.Current;
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            return null;
        }

        private static async Task<RequestedGroupNoticeEvent?> ReadRequestedNoticeAsync(
            EventSubscription<RequestedGroupNoticeEvent> notices, Guid group, CancellationToken token)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                await using var reader = notices.ReadAllAsync(deadline.Token).GetAsyncEnumerator(deadline.Token);
                while (await reader.MoveNextAsync())
                {
                    if (reader.Current.Notice.GroupId == group)
                    {
                        return reader.Current;
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            return null;
        }

        private static async Task<GroupMembershipEvent> FindBadCodersGroupAsync(EventSubscription<GroupMembershipEvent> memberships, CancellationToken token)
        {
            // Login's event queue delivers AgentGroupDataUpdate, and this subscription is created before connecting.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            await foreach (var membership in memberships.ReadAllAsync(deadline.Token))
            {
                if (membership.Name.Contains("Bad Coders", StringComparison.OrdinalIgnoreCase))
                {
                    return membership;
                }
            }

            throw new LiveCheckException("BadCodersMembershipNotReported");
        }
    }
}
