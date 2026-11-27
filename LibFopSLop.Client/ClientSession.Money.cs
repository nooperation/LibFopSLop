using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private readonly SemaphoreSlim _moneyQueries = new(1, 1);
        private MoneyBalance? _moneyBalance;

        internal MoneyBalance? GetObservedMoneyBalance()
        {
            return Volatile.Read(ref _moneyBalance);
        }

        internal async Task<MoneyBalance> GetMoneyBalanceAsync(Func<EventSubscription<MoneyBalanceUpdatedEvent>> subscribe, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _moneyQueries.WaitAsync(regionStop.Token).ConfigureAwait(false);
            try
            {
                using var updates = subscribe();
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
                try
                {
                    var baseline = await QueueMoneyBalanceQueryAsync(stop.Token).ConfigureAwait(false);
                    await foreach (var update in updates.ReadAllAsync(stop.Token).ConfigureAwait(false))
                    {
                        var balance = update.Balance;
                        if (balance.AgentId != _login!.Agent
                            || balance.TransactionId != Guid.Empty
                            || (balance.Transaction is not null && balance.Transaction.Type != 0)
                            || (baseline is { } sequence && unchecked((int)(balance.PacketSequence - sequence)) <= 0))
                        {
                            continue;
                        }
                        if (balance.Success == false)
                        {
                            throw new MoneyException("MoneyBalanceRequestRejected");
                        }
                        return balance;
                    }
                    throw new MoneyException("MoneyBalanceStreamClosed");
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
                {
                    throw new MoneyException("MoneyBalanceConfirmationTimeout");
                }
            }
            catch (MoneyException error)
            {
                _events.TryWrite(new MoneyBalanceQueryUnconfirmedEvent(error.Code));
                throw;
            }
            finally
            {
                _moneyQueries.Release();
            }
        }

        private Task<uint?> QueueMoneyBalanceQueryAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Interlocked.Increment(ref _queuedObjectCommands) > ObjectCommandLimit)
            {
                Interlocked.Decrement(ref _queuedObjectCommands);
                throw new MoneyException("MoneyBalanceCommandQueueFull");
            }
            var completion = new TaskCompletionSource<uint?>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_inbox.Writer.TryWrite(new MoneyBalanceQuery(token, completion)) == false)
            {
                Interlocked.Decrement(ref _queuedObjectCommands);
                throw new MoneyException("MoneyBalanceSessionClosed");
            }
            return completion.Task.WaitAsync(token);
        }

        private void HandleMoneyBalanceQuery(MoneyBalanceQuery query)
        {
            Interlocked.Decrement(ref _queuedObjectCommands);
            if (query.Token.IsCancellationRequested == true)
            {
                query.Completion.TrySetCanceled(query.Token);
                return;
            }
            if (_closing == true || _ready == false || _objectPackets.Count >= ObjectCommandLimit)
            {
                query.Completion.TrySetException(new MoneyException("MoneyBalanceRequestUnavailable"));
                return;
            }

            var baseline = GetObservedMoneyBalance()?.PacketSequence;
            var body = SimMessages.RequestMoneyBalance(_login!.Agent, _login.Session);
            var sent = _circuit.Send(MessageId.MoneyBalanceRequest, body, true, true, Now);
            _objectPackets.Add(sent);
            query.Completion.TrySetResult(baseline);
        }

        private void ObserveMoneyBalance(Packet packet)
        {
            if (SimMessages.TryReadMoneyBalance(packet.Body, out var reply) == false)
            {
                _events.TryWrite(new MoneyBalanceQueryUnconfirmedEvent("MalformedMoneyBalanceReply"));
                return;
            }
            if (reply.AgentId != _login!.Agent)
            {
                return;
            }

            var previous = GetObservedMoneyBalance();
            if (previous is not null && unchecked((int)(packet.Sequence - previous.PacketSequence)) <= 0)
            {
                return;
            }
            MoneyTransaction? transaction = null;
            if (reply.Transaction is { } details)
            {
                transaction = new MoneyTransaction(details.Type, details.SourceId, details.SourceIsGroup, details.DestinationId, details.DestinationIsGroup, details.Amount, details.ItemDescription);
            }
            var state = new MoneyBalance(
                reply.AgentId,
                packet.Sequence,
                reply.TransactionId,
                reply.Success,
                reply.Balance,
                reply.LandCredit,
                reply.LandCommitted,
                reply.Description,
                transaction);
            Volatile.Write(ref _moneyBalance, state);
            _events.TryWrite(new MoneyBalanceUpdatedEvent(state));
        }

        private sealed record MoneyBalanceQuery(CancellationToken Token, TaskCompletionSource<uint?> Completion) : Input;
    }
}
