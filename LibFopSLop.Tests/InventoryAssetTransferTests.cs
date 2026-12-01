using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed class InventoryAssetTransferTests
    {
        [Fact]
        public async Task InventoryAssetTransferReassemblesPacketsBeforeInfoAndRequiresExactSizeAndDone()
        {
            var parameters = TransferFixture.Parameters;
            var transfer = new InventoryAssetTransfer(GridFixture.Agent, parameters, 100);
            transfer.Receive(TransferFixture.Data(transfer.Id, 1, 1, "world"));
            transfer.Receive(TransferFixture.Data(transfer.Id, 1, 1, "world"));
            Assert.False(transfer.Completion.IsCompleted);
            transfer.Receive(TransferFixture.Info(transfer.Id, 11, parameters));
            Assert.False(transfer.Completion.IsCompleted);
            transfer.Receive(TransferFixture.Data(transfer.Id, 0, 0, "hello "));
            var result = await transfer.Completion.WaitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(parameters.AssetId, result.AssetId);
            Assert.Equal("hello world", Encoding.UTF8.GetString(result.Data.Span));
            Assert.Equal(2, result.PacketCount);
        }

        [Theory]
        [InlineData("identity")]
        [InlineData("size")]
        [InlineData("done")]
        [InlineData("conflict")]
        [InlineData("permissions")]
        public async Task InventoryAssetTransferRejectsMalformedAndRejectedWorkflows(string invalid)
        {
            var parameters = TransferFixture.Parameters;
            var transfer = new InventoryAssetTransfer(GridFixture.Agent, parameters, 100);
            if (invalid == "identity")
            {
                parameters = parameters with { ItemId = GridFixture.Session };
            }
            transfer.Receive(TransferFixture.Info(transfer.Id, invalid == "size" ? 101 : 4, parameters, invalid == "permissions" ? -3 : 0));
            if (invalid == "done")
            {
                transfer.Receive(TransferFixture.Data(transfer.Id, 0, 1, "abc"));
            }
            if (invalid == "conflict")
            {
                transfer.Receive(TransferFixture.Data(transfer.Id, 0, 0, "ab"));
                transfer.Receive(TransferFixture.Data(transfer.Id, 0, 0, "cd"));
            }

            await Assert.ThrowsAsync<InventoryAssetTransferException>(() => transfer.Completion);
        }

        [Fact]
        public async Task InventoryAssetTransferIgnoresTargetTypeAndRejectsZeroByteCompletion()
        {
            var parameters = TransferFixture.Parameters;
            var accepting = new InventoryAssetTransfer(GridFixture.Agent, parameters, 100);
            accepting.Receive(TransferFixture.Info(accepting.Id, 5, parameters, targetType: 2));
            accepting.Receive(TransferFixture.Data(accepting.Id, 0, 1, "hello"));
            Assert.Equal("hello", Encoding.UTF8.GetString((await accepting.Completion).Data.Span));

            var empty = new InventoryAssetTransfer(GridFixture.Agent, parameters, 100);
            empty.Receive(TransferFixture.Info(empty.Id, 0, parameters));
            empty.Receive(TransferFixture.Data(empty.Id, 0, 1, ""));
            Assert.Equal("InventoryAssetTransferNoData", (await Assert.ThrowsAsync<InventoryAssetTransferException>(() => empty.Completion)).Code);
        }

        [Fact]
        public async Task InventoryAssetTransferIgnoresAnotherTransferAndRejectsIncompleteStreamSuccess()
        {
            var transfer = new InventoryAssetTransfer(GridFixture.Agent, TransferFixture.Parameters, 100);
            transfer.Receive(TransferFixture.Info(GridFixture.Session, 3, TransferFixture.Parameters));
            transfer.Receive(TransferFixture.Data(GridFixture.Session, 0, 1, "abc"));
            Assert.False(transfer.Completion.IsCompleted);
            transfer.Receive(TransferFixture.Info(transfer.Id, 3, TransferFixture.Parameters));
            transfer.Receive(TransferFixture.Data(transfer.Id, 0, 0, "abc"));
            Assert.False(transfer.Completion.IsCompleted);
            transfer.Receive(new Packet(MessageId.TransferAbort, 1, SimMessages.AbortAssetTransfer(transfer.Id), PacketFlags.None, []));
            Assert.Equal("InventoryAssetTransferAborted", (await Assert.ThrowsAsync<InventoryAssetTransferException>(() => transfer.Completion)).Code);
        }
    }

    internal static class TransferFixture
    {
        internal static SimInventoryAssetParameters Parameters { get; } = new(
            GridFixture.Agent,
            GridFixture.Session,
            GridFixture.Agent,
            Guid.Parse("12345678-1234-5678-1234-123456789abc"),
            Guid.Parse("12340000-0000-0000-0000-000000000001"),
            Guid.Parse("12340000-0000-0000-0000-000000000002"),
            10);

        internal static Packet Info(Guid id, int size, SimInventoryAssetParameters parameters, int status = 0, int targetType = 0)
        {
            using var body = new MemoryStream();
            using var writer = new BinaryWriter(body);
            writer.Write(id.ToByteArray(bigEndian: true));
            writer.Write(SimMessages.AssetTransferChannel);
            writer.Write(targetType);
            writer.Write(status);
            writer.Write(size);
            var packed = SimMessages.PackInventoryAssetParameters(parameters);
            writer.Write((ushort)packed.Length);
            writer.Write(packed);
            return new Packet(MessageId.TransferInfo, 1, body.ToArray(), PacketFlags.Reliable, []);
        }

        internal static Packet Data(Guid id, int packetNumber, int status, string text)
        {
            using var body = new MemoryStream();
            using var writer = new BinaryWriter(body);
            writer.Write(id.ToByteArray(bigEndian: true));
            writer.Write(SimMessages.AssetTransferChannel);
            writer.Write(packetNumber);
            writer.Write(status);
            var data = Encoding.UTF8.GetBytes(text);
            writer.Write((ushort)data.Length);
            writer.Write(data);
            return new Packet(MessageId.TransferPacket, 1, body.ToArray(), PacketFlags.Reliable, []);
        }
    }
}
