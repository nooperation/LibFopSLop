using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int MaximumRecentMoneyTransactions = 30;
        private const int MoneyTransactionPopSize = 12;
        private readonly SemaphoreSlim _moneyQueries = new(1, 1);
        private readonly Queue<Guid> _recentMoneyTransactions = new();
        private MoneyBalance? _moneyBalance;
        private int _moneyBalanceGeneration;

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

            // Packet sequences are circuit-scoped; a region change restarts them, so only filter duplicates
            // within the current circuit while keeping the last observed balance.
            var previous = GetObservedMoneyBalance();
            if (previous is not null && _moneyBalanceGeneration == _regionCircuitGeneration
                && unchecked((int)(packet.Sequence - previous.PacketSequence)) <= 0)
            {
                return;
            }
            _moneyBalanceGeneration = _regionCircuitGeneration;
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
            var duplicateTransaction = false;
            if (reply.TransactionId != Guid.Empty)
            {
                duplicateTransaction = _recentMoneyTransactions.Contains(reply.TransactionId);
                if (duplicateTransaction == false)
                {
                    if (_recentMoneyTransactions.Count > MaximumRecentMoneyTransactions)
                    {
                        for (var index = 0; index < MoneyTransactionPopSize && _recentMoneyTransactions.Count > 0; index++)
                        {
                            _recentMoneyTransactions.Dequeue();
                        }
                    }

                    _recentMoneyTransactions.Enqueue(reply.TransactionId);
                }
            }

            // The viewer always updates the balance but suppresses a repeated transaction notification.
            if (duplicateTransaction == false)
            {
                _events.TryWrite(new MoneyBalanceUpdatedEvent(state));
            }
        }

        private sealed record MoneyBalanceQuery(CancellationToken Token, TaskCompletionSource<uint?> Completion) : Input;
        /// <summary>
        /// Sends the viewer's <c>give_money</c> body (MoneyTransferRequest, gift type) and waits for the matching successful
        /// MoneyBalanceReply. The peer's balance update is the completion evidence; this call reports the sender's reply.
        /// </summary>
        public Task<MoneyBalance> GiveMoneyAsync(Guid destination, int amount, string description, CancellationToken token)
        {
            return GiveMoneyAsync(destination, amount, description, destinationIsGroup: false, token);
        }

        public async Task<MoneyBalance> GiveMoneyAsync(Guid destination, int amount, string description,
            bool destinationIsGroup, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(destination, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
            ArgumentNullException.ThrowIfNull(description);
            CheckAffordability(amount);
            var login = _login!;
            var body = SimMessages.MoneyTransferRequest(login.Agent, login.Session, login.Agent, destination,
                destinationIsGroup ? (byte)0x2 : (byte)0x0, amount, 0, 0, SimMessages.GiftTransactionType, description);
            return await TransferAndAwaitAsync(
                () => SendRawAsync(MessageId.MoneyTransferRequest, body, true, true, token),
                SimMessages.GiftTransactionType, amount, "MoneyTransferTimeout", token).ConfigureAwait(false);
        }

        public async Task<MoneyBalance> PayObjectAsync(Guid objectId, int amount, string description, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
            ArgumentNullException.ThrowIfNull(description);
            CheckAffordability(amount);
            var login = _login!;
            var body = SimMessages.MoneyTransferRequest(login.Agent, login.Session, login.Agent, objectId, 0, amount,
                0, 0, SimMessages.PayObjectTransactionType, description);
            return await TransferAndAwaitAsync(async () =>
            {
                if (Objects.TryGetObserved(objectId, out _) == true)
                {
                    await QueueObjectPacketToRegionAsync(objectId, MessageId.MoneyTransferRequest, body, token)
                        .ConfigureAwait(false);
                }
                else
                {
                    await SendRawAsync(MessageId.MoneyTransferRequest, body, true, true, token).ConfigureAwait(false);
                }
            }, SimMessages.PayObjectTransactionType, amount, "MoneyTransferTimeout", token).ConfigureAwait(false);
        }

        public async Task<MoneyBalance> PayUploadChargeAsync(int amount, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
            CheckAffordability(amount);
            var login = _login!;
            var body = SimMessages.MoneyTransferRequest(login.Agent, login.Session, login.Agent, Guid.Empty, 0, amount,
                0, 0, SimMessages.UploadChargeTransactionType, string.Empty);
            return await TransferAndAwaitAsync(
                () => SendRawAsync(MessageId.MoneyTransferRequest, body, true, true, token),
                SimMessages.UploadChargeTransactionType, amount, "MoneyTransferTimeout", token).ConfigureAwait(false);
        }

        private void CheckAffordability(int amount)
        {
            if (GetObservedMoneyBalance() is { } balance && balance.Amount < amount)
            {
                throw new MoneyException("InsufficientFunds");
            }
        }

        private async Task<MoneyBalance> TransferAndAwaitAsync(Func<Task> send, int transactionType, int amount,
            string timeoutCode, CancellationToken token)
        {
            using var subscription = _events.Subscribe<MoneyBalanceUpdatedEvent>(16);
            using var pumpStop = CancellationTokenSource.CreateLinkedTokenSource(_stopToken);
            var match = PumpTransactionReplyAsync(subscription, transactionType, amount, pumpStop.Token);
            try
            {
                await send().ConfigureAwait(false);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
                try
                {
                    return await match.WaitAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
                {
                    throw new MoneyException(timeoutCode);
                }
            }
            finally
            {
                await pumpStop.CancelAsync().ConfigureAwait(false);
                try
                {
                    await match.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (MoneyException)
                {
                }
            }
        }

        private static async Task<MoneyBalance> PumpTransactionReplyAsync(EventSubscription<MoneyBalanceUpdatedEvent> subscription,
            int transactionType, int amount, CancellationToken token)
        {
            await foreach (var update in subscription.ReadAllAsync(token).ConfigureAwait(false))
            {
                var balance = update.Balance;
                if (balance.Transaction is { } transaction
                    && transaction.Type == transactionType
                    && transaction.Amount == amount)
                {
                    if (balance.Success == true)
                    {
                        return balance;
                    }

                    throw new MoneyException("MoneyTransferFailed");
                }
            }

            throw new MoneyException("MoneyTransferClosed");
        }

        /// <summary>
        /// Buys one object with the viewer's ObjectBuy body. The sale type and price come from the caller because the viewer
        /// packs the values it read back. Returns the buyer's successful MoneyBalanceReply; ownership must still be re-read.
        /// </summary>
        public async Task<MoneyBalance> BuyObjectAsync(ulong regionHandle, uint localId, ObjectSaleType saleType, int salePrice, Guid categoryId,
            CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfZero(localId);
            ArgumentOutOfRangeException.ThrowIfNegative(salePrice);
            var login = _login!;
            using var subscription = _events.Subscribe<MoneyBalanceUpdatedEvent>(16);
            using var pumpStop = CancellationTokenSource.CreateLinkedTokenSource(_stopToken);
            var match = PumpPurchaseReplyAsync(subscription, pumpStop.Token);
            try
            {
                var body = SimMessages.ObjectBuy(login.Agent, login.Session, _activeGroup?.GroupId ?? Guid.Empty, categoryId,
                    [(localId, (byte)saleType, salePrice)]);
                await QueuePacketToRegionAsync(regionHandle, MessageId.ObjectBuy, body, reliable: true, token).ConfigureAwait(false);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
                try
                {
                    return await match.WaitAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
                {
                    throw new MoneyException("ObjectBuyTimeout");
                }
            }
            finally
            {
                await pumpStop.CancelAsync().ConfigureAwait(false);
                try
                {
                    await match.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }

        private static async Task<MoneyBalance> PumpPurchaseReplyAsync(EventSubscription<MoneyBalanceUpdatedEvent> subscription,
            CancellationToken token)
        {
            await foreach (var update in subscription.ReadAllAsync(token).ConfigureAwait(false))
            {
                var balance = update.Balance;
                // The simulator may report a transaction row or a balance-only reply; either way the amount must match.
                // The simulator answers a purchase with a transaction row even when it refuses it, so return that reply and
                // let the caller decide; a balance-only reply cannot belong to this request.
                if (balance.Transaction is { } transaction && transaction.Type == SimMessages.ObjectSaleTransactionType)
                {
                    return balance;
                }
            }

            throw new MoneyException("ObjectBuyClosed");
        }
    }
}