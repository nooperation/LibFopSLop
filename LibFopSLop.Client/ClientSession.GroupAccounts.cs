using System.Collections.Concurrent;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>Group money summary rows; interval 0 is this period and 1 the previous one.</summary>
    public sealed record GroupAccountSummary(Guid GroupId, Guid RequestId, int IntervalDays, int CurrentInterval,
        string StartDate, int Balance, int TotalCredits, int TotalDebits, int ObjectTaxCurrent, int LightTaxCurrent,
        int LandTaxCurrent, int GroupTaxCurrent, int ParcelDirectoryFeeCurrent, int ObjectTaxEstimate,
        int LightTaxEstimate, int LandTaxEstimate, int GroupTaxEstimate, int ParcelDirectoryFeeEstimate,
        int NonExemptMembers, string LastTaxDate, string TaxDate);

    public sealed record GroupAccountDetail(string Description, int Amount);

    public sealed record GroupAccountDetails(Guid GroupId, Guid RequestId, int IntervalDays, int CurrentInterval,
        string StartDate, IReadOnlyList<GroupAccountDetail> Rows, int Total);

    /// <summary>One money transaction row; Type keeps the grid's numeric code.</summary>
    public sealed record GroupAccountTransaction(string Time, string User, int Type, string Item, int Amount);

    public sealed record GroupAccountTransactions(Guid GroupId, Guid RequestId, int IntervalDays, int CurrentInterval,
        string StartDate, IReadOnlyList<GroupAccountTransaction> Rows);

    public sealed record GroupAccountSummaryReceivedEvent(GroupAccountSummary Summary) : ClientEvent;

    public sealed record GroupAccountDetailsReceivedEvent(GroupAccountDetails Details) : ClientEvent;

    public sealed record GroupAccountTransactionsReceivedEvent(GroupAccountTransactions Transactions) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<object>> _groupAccountRequests = new();

        public Task<GroupAccountSummary> GetGroupAccountSummaryAsync(Guid groupId, int intervalDays, int currentInterval, CancellationToken token)
        {
            ValidateGroupAccountRequest(groupId, intervalDays, currentInterval);
            return SendGroupAccountMessageAsync<GroupAccountSummary>(MessageId.GroupAccountSummaryRequest, groupId,
                intervalDays, currentInterval, "GroupAccountSummaryTimeout", token);
        }

        public Task<GroupAccountDetails> GetGroupAccountDetailsAsync(Guid groupId, int intervalDays, int currentInterval, CancellationToken token)
        {
            ValidateGroupAccountRequest(groupId, intervalDays, currentInterval);
            return SendGroupAccountMessageAsync<GroupAccountDetails>(MessageId.GroupAccountDetailsRequest, groupId,
                intervalDays, currentInterval, "GroupAccountDetailsTimeout", token);
        }

        public Task<GroupAccountTransactions> GetGroupAccountTransactionsAsync(Guid groupId, int intervalDays, int currentInterval, CancellationToken token)
        {
            ValidateGroupAccountRequest(groupId, intervalDays, currentInterval);
            return SendGroupAccountMessageAsync<GroupAccountTransactions>(MessageId.GroupAccountTransactionsRequest, groupId,
                intervalDays, currentInterval, "GroupAccountTransactionsTimeout", token);
        }

        private async Task<T> SendGroupAccountMessageAsync<T>(MessageId kind, Guid groupId, int intervalDays, int currentInterval, string timeoutCode, CancellationToken token)
        {
            var login = _login!;
            var requestId = Guid.NewGuid();
            var completion = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_groupAccountRequests.Count >= 64 || _groupAccountRequests.TryAdd(requestId, completion) == false)
            {
                throw new GroupException("GroupAccountRequestInProgress");
            }

            try
            {
                // All three templates share the same AgentData/MoneyData layout.
                var body = kind switch
                {
                    MessageId.GroupAccountSummaryRequest => SimMessages.GroupAccountSummaryRequest(login.Agent, login.Session, groupId, requestId, intervalDays, currentInterval),
                    MessageId.GroupAccountDetailsRequest => SimMessages.GroupAccountDetailsRequest(login.Agent, login.Session, groupId, requestId, intervalDays, currentInterval),
                    MessageId.GroupAccountTransactionsRequest => SimMessages.GroupAccountTransactionsRequest(login.Agent, login.Session, groupId, requestId, intervalDays, currentInterval),
                    _ => throw new ArgumentOutOfRangeException(nameof(kind)),
                };
                await Objects.SendAsync(kind, body, token).ConfigureAwait(false);
                var reply = await AwaitGroupAccountReplyAsync(completion, timeoutCode, token).ConfigureAwait(false);
                ValidateGroupAccountReply(reply, intervalDays, currentInterval);
                return (T)reply;
            }
            finally
            {
                _groupAccountRequests.TryRemove(requestId, out _);
            }
        }

        private async Task<object> AwaitGroupAccountReplyAsync(TaskCompletionSource<object> completion, string timeoutCode, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            try
            {
                return await completion.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw new GroupException(timeoutCode);
            }
        }

        private void ObserveGroupAccount(Packet packet)
        {
            switch (packet.Message)
            {
                case MessageId.GroupAccountSummaryReply:
                    if (SimMessages.TryReadGroupAccountSummary(packet.Body, out var summary) == false)
                    {
                        return;
                    }

                    var summaryRecord = new GroupAccountSummary(summary.GroupId, summary.RequestId, summary.IntervalDays,
                        summary.CurrentInterval, summary.StartDate, summary.Balance, summary.TotalCredits,
                        summary.TotalDebits, summary.ObjectTaxCurrent, summary.LightTaxCurrent, summary.LandTaxCurrent,
                        summary.GroupTaxCurrent, summary.ParcelDirFeeCurrent, summary.ObjectTaxEstimate,
                        summary.LightTaxEstimate, summary.LandTaxEstimate, summary.GroupTaxEstimate,
                        summary.ParcelDirFeeEstimate, summary.NonExemptMembers, summary.LastTaxDate, summary.TaxDate);
                    if (CompleteGroupAccount(summary.RequestId, summaryRecord) == false)
                    {
                        _events.TryWrite(new GroupAccountSummaryReceivedEvent(summaryRecord));
                    }

                    break;
                case MessageId.GroupAccountDetailsReply:
                    if (SimMessages.TryReadGroupAccountDetails(packet.Body, out var details) == false)
                    {
                        return;
                    }

                    var detailRows = details.Rows.Select(row => new GroupAccountDetail(row.Description, row.Amount)).ToArray();
                    var detailRecord = new GroupAccountDetails(details.GroupId, details.RequestId, details.IntervalDays,
                        details.CurrentInterval, details.StartDate, Array.AsReadOnly(detailRows), detailRows.Sum(row => row.Amount));
                    if (CompleteGroupAccount(details.RequestId, detailRecord) == false)
                    {
                        _events.TryWrite(new GroupAccountDetailsReceivedEvent(detailRecord));
                    }

                    break;
                case MessageId.GroupAccountTransactionsReply:
                    if (SimMessages.TryReadGroupAccountTransactions(packet.Body, out var transactions) == false)
                    {
                        return;
                    }

                    var transactionRows = transactions.Rows
                        .Select(row => new GroupAccountTransaction(row.Time, row.User, row.Type, row.Item, row.Amount))
                        .ToArray();
                    var transactionRecord = new GroupAccountTransactions(transactions.GroupId, transactions.RequestId,
                        transactions.IntervalDays, transactions.CurrentInterval, transactions.StartDate,
                        Array.AsReadOnly(transactionRows));
                    if (CompleteGroupAccount(transactions.RequestId, transactionRecord) == false)
                    {
                        _events.TryWrite(new GroupAccountTransactionsReceivedEvent(transactionRecord));
                    }

                    break;
            }
        }

        private bool CompleteGroupAccount(Guid requestId, object reply)
        {
            return _groupAccountRequests.TryGetValue(requestId, out var completion) == true && completion.TrySetResult(reply);
        }

        private static void ValidateGroupAccountReply(object reply, int intervalDays, int currentInterval)
        {
            // The viewer discards a details or transactions reply whose interval does not match the request.
            var (replyDays, replyInterval) = reply switch
            {
                GroupAccountSummary summary => (summary.IntervalDays, summary.CurrentInterval),
                GroupAccountDetails details => (details.IntervalDays, details.CurrentInterval),
                GroupAccountTransactions transactions => (transactions.IntervalDays, transactions.CurrentInterval),
                _ => throw new ArgumentOutOfRangeException(nameof(reply)),
            };
            if (replyDays != intervalDays || replyInterval != currentInterval)
            {
                throw new GroupException("GroupAccountIntervalMismatch");
            }
        }

        private static void ValidateGroupAccountRequest(Guid groupId, int intervalDays, int currentInterval)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            if (intervalDays is not (0 or 1 or 7 or 30))
            {
                throw new ArgumentOutOfRangeException(nameof(intervalDays), "Use the viewer's 0, 1, 7 or 30 day interval.");
            }

            if (currentInterval is not (0 or 1))
            {
                throw new ArgumentOutOfRangeException(nameof(currentInterval), "Use 0 for this period or 1 for the previous one.");
            }
        }
    }
}
