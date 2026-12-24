namespace LibFopSLop.Client
{
    public sealed record MoneyTransaction(int Type, Guid SourceId, bool SourceIsGroup, Guid DestinationId, bool DestinationIsGroup, int Amount, string ItemDescription)
    {
        public override string ToString()
        {
            return nameof(MoneyTransaction);
        }
    }

    public sealed record MoneyBalance(
        Guid AgentId,
        uint PacketSequence,
        Guid TransactionId,
        bool Success,
        int Amount,
        int LandCredit,
        int LandCommitted,
        string Description,
        MoneyTransaction? Transaction)
    {
        public override string ToString()
        {
            return nameof(MoneyBalance);
        }
    }

    public sealed record MoneyBalanceUpdatedEvent(MoneyBalance Balance) : ClientEvent;
    public sealed record MoneyBalanceQueryUnconfirmedEvent(string Code) : ClientEvent;

    public sealed class MoneyException : Exception
    {
        public MoneyException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }

    public sealed class MoneyClient
    {
        private readonly SecondLifeClient _client;

        internal MoneyClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>Latest own-agent balance observation, or null when none has arrived. Not a transaction history or a fabricated zero.</summary>
        public MoneyBalance? ObservedBalance => _client.GetConnectedSession().GetObservedMoneyBalance();

        /// <summary>Requests a pure balance update using the viewer's null transaction ID. Requires a peer reply; does not spend or transfer funds.</summary>
        /// <summary>
        /// Gives L$ to another resident with the viewer's MoneyTransferRequest gift body and returns the sender's
        /// MoneyBalanceReply. Verify the peer's balance separately; a send alone is not a completed transfer.
        /// </summary>
        public Task<MoneyBalance> GiveAsync(Guid resident, int amount, string description = "", CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(resident, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
            _client.Rlv.DemandPay();
            return _client.GetConnectedSession().GiveMoneyAsync(resident, amount, description ?? string.Empty, cancellationToken);
        }
        /// <summary>Gives L$ to a group with the viewer's destination-group transaction flag.</summary>
        public Task<MoneyBalance> GiveToGroupAsync(Guid group, int amount, string description = "", CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(group, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
            return _client.GetConnectedSession().GiveMoneyAsync(group, amount, description ?? string.Empty, true, cancellationToken);
        }

        /// <summary>Pays an object with TRANS_PAY_OBJECT and returns the sender's matching balance reply.</summary>
        public Task<MoneyBalance> PayObjectAsync(Guid objectId, int amount, string description = "", CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
            _client.Rlv.DemandBuy();
            return _client.GetConnectedSession().PayObjectAsync(objectId, amount, description ?? string.Empty, cancellationToken);
        }

        /// <summary>Sends the viewer's TRANS_UPLOAD_CHARGE with a null destination.</summary>
        public Task<MoneyBalance> PayUploadChargeAsync(int amount, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
            return _client.GetConnectedSession().PayUploadChargeAsync(amount, cancellationToken);
        }

        public Task<MoneyBalance> GetBalanceAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetMoneyBalanceAsync(() => _client.Subscribe<MoneyBalanceUpdatedEvent>(), cancellationToken);
        }
    }
}
