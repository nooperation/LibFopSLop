namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        /// <summary>Transaction type for a resident gift transfer (`lltransactiontypes.h` <c>TRANS_GIFT</c>).</summary>
        public const int GiftTransactionType = 5001;
        public const int PayObjectTransactionType = 5008;
        public const int UploadChargeTransactionType = 1101;

        /// <summary>
        /// MoneyTransferRequest (Low 311, Zerocoded): the viewer's <c>give_money</c> body. Flags packs the recipient group bit and
        /// both aggregate-permission fields are AP_EMPTY for an ordinary gift.
        /// </summary>
        internal static byte[] MoneyTransferRequest(
            Guid agent,
            Guid session,
            Guid source,
            Guid destination,
            byte flags,
            int amount,
            byte aggregatePermNextOwner,
            byte aggregatePermInventory,
            int transactionType,
            string description)
        {
            ArgumentNullException.ThrowIfNull(description);
            var descriptionSize = StringPayloadSize(description);
            if (descriptionSize > byte.MaxValue)
            {
                throw new ArgumentException("The transfer description must fit in one byte length prefix.", nameof(description));
            }

            var body = AgentBody(agent, session, 2 * GuidSize + sizeof(byte) + sizeof(int) + 2 * sizeof(byte) + sizeof(int) + 1 + descriptionSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(source);
            writer.Guid(destination);
            writer.UInt8(flags);
            writer.Int32(amount);
            writer.UInt8(aggregatePermNextOwner);
            writer.UInt8(aggregatePermInventory);
            writer.Int32(transactionType);
            writer.String8(description);
            return body;
        }
    }
}
