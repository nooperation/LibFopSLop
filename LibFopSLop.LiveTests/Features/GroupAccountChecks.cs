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
            }));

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

            var observerProfile = await observer.Avatar.GetProfileAsync(owner.Avatar.Id, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "group-account",
                code = "PeerProfileStillReadable",
                groups = observerProfile.Groups?.Count ?? 0,
            }));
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
