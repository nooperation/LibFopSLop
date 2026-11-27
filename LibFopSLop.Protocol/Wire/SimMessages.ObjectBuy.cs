namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        /// <summary>Transaction type for an object sale (`lltransactiontypes.h` <c>TRANS_OBJECT_SALE</c>).</summary>
        public const int ObjectSaleTransactionType = 5000;

        /// <summary>
        /// ObjectBuy (Low 102, Zerocoded): the viewer's buy body. GroupID and CategoryID travel in AgentData (the folder that
        /// receives a derezzed copy); each ObjectData row carries the local id, sale type and the price the viewer read back.
        /// </summary>
        internal static byte[] ObjectBuy(Guid agent, Guid session, Guid groupId, Guid categoryId,
            IReadOnlyList<(uint LocalId, byte SaleType, int SalePrice)> items)
        {
            ArgumentNullException.ThrowIfNull(items);
            if (items.Count is <= 0 or > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(items));
            }

            var body = AgentBody(agent, session, 2 * GuidSize + 1 + items.Count * (sizeof(uint) + sizeof(byte) + sizeof(int)));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(groupId);
            writer.Guid(categoryId);
            writer.BlockCount(checked((byte)items.Count));
            foreach (var item in items)
            {
                writer.UInt32(item.LocalId);
                writer.UInt8(item.SaleType);
                writer.Int32(item.SalePrice);
            }

            return body;
        }
    }
}