using System.Collections.Concurrent;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>Group money summary rows; interval 0 is this period and 1 the previous one.</summary>
    public sealed record GroupAccountSummary(
        Guid GroupId,
        Guid RequestId,
        int IntervalDays,
        int CurrentInterval,
        string StartDate,
        int Balance,
        int TotalCredits,
        int TotalDebits,
        int ObjectTaxCurrent,
        int LightTaxCurrent,
        int LandTaxCurrent,
        int GroupTaxCurrent,
        int ParcelDirectoryFeeCurrent,
        int ObjectTaxEstimate,
        int LightTaxEstimate,
        int LandTaxEstimate,
        int GroupTaxEstimate,
        int ParcelDirectoryFeeEstimate,
        int NonExemptMembers,
        string LastTaxDate,
        string TaxDate)
    {
        public Guid AgentId { get; init; }
    }

    public sealed record GroupAccountDetail(string Description, int Amount);

    public sealed record GroupAccountDetails(Guid GroupId, Guid RequestId, int IntervalDays, int CurrentInterval, string StartDate, IReadOnlyList<GroupAccountDetail> Rows, int Total)
    {
        public Guid AgentId { get; init; }
    }

    /// <summary>One money transaction row; Type keeps the grid's numeric code.</summary>
    public sealed record GroupAccountTransaction(string Time, string User, int Type, string Item, int Amount);

    public sealed record GroupAccountTransactions(Guid GroupId, Guid RequestId, int IntervalDays, int CurrentInterval, string StartDate, IReadOnlyList<GroupAccountTransaction> Rows)
    {
        public Guid AgentId { get; init; }
    }

    public sealed record GroupAccountSummaryReceivedEvent(GroupAccountSummary Summary) : ClientEvent;

    public sealed record GroupAccountDetailsReceivedEvent(GroupAccountDetails Details) : ClientEvent;

    public sealed record GroupAccountTransactionsReceivedEvent(GroupAccountTransactions Transactions) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private readonly ConcurrentDictionary<Guid, GroupAccountPending> _groupAccountRequests = new();
        private readonly ConcurrentDictionary<Guid, byte> _groupAccountOpenRequests = new();

        /// <summary>
        /// GroupAccountTransactionsReply has no terminator; the viewer appends every matching packet to the panel. The
        /// request task returns once no further page has arrived for this idle window.
        /// </summary>
        private static readonly TimeSpan TransactionPageQuiesce = TimeSpan.FromMilliseconds(500);

        public Task<GroupAccountSummary> GetGroupAccountSummaryAsync(Guid groupId, int intervalDays, int currentInterval, CancellationToken token)
        {
            ValidateGroupAccountRequest(groupId, intervalDays, currentInterval);
            return SendGroupAccountMessageAsync<GroupAccountSummary>(MessageId.GroupAccountSummaryRequest, groupId, intervalDays, currentInterval, "GroupAccountSummaryTimeout", token);
        }

        public Task<GroupAccountDetails> GetGroupAccountDetailsAsync(Guid groupId, int intervalDays, int currentInterval, CancellationToken token)
        {
            ValidateGroupAccountRequest(groupId, intervalDays, currentInterval);
            return SendGroupAccountMessageAsync<GroupAccountDetails>(MessageId.GroupAccountDetailsRequest, groupId, intervalDays, currentInterval, "GroupAccountDetailsTimeout", token);
        }

        public Task<GroupAccountTransactions> GetGroupAccountTransactionsAsync(Guid groupId, int intervalDays, int currentInterval, CancellationToken token)
        {
            ValidateGroupAccountRequest(groupId, intervalDays, currentInterval);
            return SendGroupAccountMessageAsync<GroupAccountTransactions>(MessageId.GroupAccountTransactionsRequest, groupId, intervalDays, currentInterval, "GroupAccountTransactionsTimeout", token);
        }

        private async Task<T> SendGroupAccountMessageAsync<T>(MessageId kind, Guid groupId, int intervalDays, int currentInterval, string timeoutCode, CancellationToken token)
        {
            var login = _login!;
            var requestId = Guid.NewGuid();
            var completion = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = new GroupAccountPending(groupId, intervalDays, currentInterval, completion);
            if (_groupAccountRequests.Count >= 64 || _groupAccountRequests.TryAdd(requestId, pending) == false)
            {
                throw new GroupException("GroupAccountRequestInProgress");
            }
            if (_groupAccountOpenRequests.Count >= 64)
            {
                _groupAccountOpenRequests.TryRemove(_groupAccountOpenRequests.Keys.First(), out _);
            }
            _groupAccountOpenRequests[requestId] = 0;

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
                pending.CancelQuiesce();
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

                    var summaryRecord = new GroupAccountSummary(
                        summary.GroupId,
                        summary.RequestId,
                        summary.IntervalDays,
                        summary.CurrentInterval,
                        summary.StartDate,
                        summary.Balance,
                        summary.TotalCredits,
                        summary.TotalDebits,
                        summary.ObjectTaxCurrent,
                        summary.LightTaxCurrent,
                        summary.LandTaxCurrent,
                        summary.GroupTaxCurrent,
                        summary.ParcelDirFeeCurrent,
                        summary.ObjectTaxEstimate,
                        summary.LightTaxEstimate,
                        summary.LandTaxEstimate,
                        summary.GroupTaxEstimate,
                        summary.ParcelDirFeeEstimate,
                        summary.NonExemptMembers,
                        summary.LastTaxDate,
                        summary.TaxDate)
                    {
                        AgentId = summary.AgentId,
                    };
                    if (CompleteGroupAccount(summary.RequestId, summary.AgentId, summary.GroupId, summaryRecord) == true)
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
                        details.CurrentInterval, details.StartDate, Array.AsReadOnly(detailRows), detailRows.Sum(row => row.Amount))
                    {
                        AgentId = details.AgentId,
                    };
                    CompleteGroupAccount(details.RequestId, details.AgentId, details.GroupId, detailRecord);
                    // The viewer replaces the details panel for every reply carrying the open request id.
                    if (details.AgentId == AgentId && details.GroupId != Guid.Empty
                        && _groupAccountOpenRequests.ContainsKey(details.RequestId) == true)
                    {
                        _events.TryWrite(new GroupAccountDetailsReceivedEvent(detailRecord));
                    }

                    break;
                case MessageId.GroupAccountTransactionsReply:
                    if (SimMessages.TryReadGroupAccountTransactions(packet.Body, out var transactions) == false)
                    {
                        return;
                    }

                    // The viewer maps the request id to an open panel and drops replies for another group or an
                    // out-of-date interval (llpanelgrouplandmoney.cpp:1320-1342, 1218-1240).
                    if (transactions.AgentId != AgentId || transactions.GroupId == Guid.Empty
                        || _groupAccountRequests.TryGetValue(transactions.RequestId, out var pending) == false
                        || pending.GroupId != transactions.GroupId
                        || pending.IntervalDays != transactions.IntervalDays
                        || pending.CurrentInterval != transactions.CurrentInterval)
                    {
                        return;
                    }

                    var transactionRows = transactions.Rows
                        .Select(row => new GroupAccountTransaction(row.Time, row.User, row.Type, row.Item, row.Amount))
                        .ToArray();
                    var transactionRecord = new GroupAccountTransactions(
                        transactions.GroupId,
                        transactions.RequestId,
                        transactions.IntervalDays,
                        transactions.CurrentInterval,
                        transactions.StartDate,
                        Array.AsReadOnly(transactionRows))
                    {
                        AgentId = transactions.AgentId,
                    };
                    GroupAccountTransactions accumulated;
                    lock (pending.Gate)
                    {
                        pending.Header ??= transactionRecord;
                        pending.Transactions.AddRange(transactionRows);
                        accumulated = pending.Header with { Rows = Array.AsReadOnly(pending.Transactions.ToArray()) };
                    }

                    ScheduleTransactionCompletion(pending);
                    if (_groupAccountOpenRequests.ContainsKey(transactions.RequestId) == true)
                    {
                        _events.TryWrite(new GroupAccountTransactionsReceivedEvent(accumulated));
                    }

                    break;
            }
        }

        private void ScheduleTransactionCompletion(GroupAccountPending pending)
        {
            CancellationTokenSource delay;
            lock (pending.Gate)
            {
                pending.Quiesce?.Cancel();
                delay = CancellationTokenSource.CreateLinkedTokenSource(_stopToken);
                pending.Quiesce = delay;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TransactionPageQuiesce, _services.Time, delay.Token).ConfigureAwait(false);
                    GroupAccountTransactions? result = null;
                    lock (pending.Gate)
                    {
                        if (ReferenceEquals(pending.Quiesce, delay) == false || pending.Header is null)
                        {
                            return;
                        }

                        pending.Quiesce = null;
                        result = pending.Header with { Rows = Array.AsReadOnly(pending.Transactions.ToArray()) };
                    }

                    pending.Completion.TrySetResult(result);
                }
                catch (OperationCanceledException)
                {
                }
                finally
                {
                    delay.Dispose();
                }
            });
        }

        private bool CompleteGroupAccount(Guid requestId, Guid agentId, Guid groupId, object reply)
        {
            if (agentId != AgentId || _groupAccountRequests.TryGetValue(requestId, out var pending) == false || pending.GroupId != groupId)
            {
                return false;
            }

            return pending.Completion.TrySetResult(reply);
        }

        private sealed class GroupAccountPending(Guid groupId, int intervalDays, int currentInterval, TaskCompletionSource<object> completion)
        {
            public Guid GroupId { get; } = groupId;
            public int IntervalDays { get; } = intervalDays;
            public int CurrentInterval { get; } = currentInterval;
            public TaskCompletionSource<object> Completion { get; } = completion;

            /// <summary>Guards the transaction accumulator and quiesce timer across the event loop and timer task.</summary>
            public object Gate { get; } = new();

            public List<GroupAccountTransaction> Transactions { get; } = [];
            public GroupAccountTransactions? Header { get; set; }
            public CancellationTokenSource? Quiesce { get; set; }

            public void CancelQuiesce()
            {
                lock (Gate)
                {
                    Quiesce?.Cancel();
                    Quiesce = null;
                }
            }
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

            if (currentInterval is < 0 or > 8)
            {
                throw new ArgumentOutOfRangeException(nameof(currentInterval), "Use the viewer's 0-8 period selector.");
            }
        }
    }
}
