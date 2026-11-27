using System.Buffers.Binary;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task BalanceQueryRequiresNewOwnPureReplyRatherThanAckOrCachedState(bool timeout, bool rejected)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var updates = client.Subscribe<MoneyBalanceUpdatedEvent>();
            await using var reader = updates.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.Null(client.Money.ObservedBalance);
                grid.Simulator.Send(MessageId.MoneyBalanceReply, 1000, MoneyReplyBody(GridFixture.Agent, Guid.Empty, 777));
                await ExpectEventAsync<MoneyBalanceUpdatedEvent>(reader, _ => true);
                var lookup = client.Money.GetBalanceAsync(token);
                var request = await grid.Simulator.ExpectAsync(MessageId.MoneyBalanceRequest, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.True((request.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(48, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(Guid.Empty, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                Assert.False(lookup.IsCompleted);
                grid.Simulator.Ack(1001, request.Sequence);
                grid.Simulator.Send(MessageId.MoneyBalanceReply, 1002, MoneyReplyBody(GridFixture.Session, Guid.Empty, 999));
                grid.Simulator.Send(MessageId.MoneyBalanceReply, 1004, MoneyReplyBody(GridFixture.Agent, GridFixture.Session, 888));
                var transaction = await ExpectEventAsync<MoneyBalanceUpdatedEvent>(reader, _ => true);
                Assert.Equal(888, transaction.Balance.Amount);
                Assert.False(lookup.IsCompleted);
                grid.Simulator.Send(MessageId.MoneyBalanceReply, 1003, MoneyReplyBody(GridFixture.Agent, Guid.Empty, 1));
                if (timeout == true)
                {
                    grid.Clock.Advance(TimeSpan.FromSeconds(21));
                    Assert.Equal("MoneyBalanceConfirmationTimeout", (await Assert.ThrowsAsync<MoneyException>(() => lookup)).Code);
                    Assert.Equal(888, client.Money.ObservedBalance!.Amount);
                    return;
                }

                grid.Simulator.Send(MessageId.MoneyBalanceReply, 1005, MoneyReplyBody(GridFixture.Agent, Guid.Empty, 1234, success: rejected == false));
                var latest = await ExpectEventAsync<MoneyBalanceUpdatedEvent>(reader, _ => true);
                Assert.Equal(1005u, latest.Balance.PacketSequence);
                if (rejected == true)
                {
                    Assert.Equal("MoneyBalanceRequestRejected", (await Assert.ThrowsAsync<MoneyException>(() => lookup)).Code);
                    return;
                }
                var balance = await lookup;
                Assert.Equal(1234, balance.Amount);
                Assert.Equal(512, balance.LandCredit);
                Assert.Equal(128, balance.LandCommitted);
                Assert.Equal(balance, client.Money.ObservedBalance);
                Assert.Equal(0, balance.Transaction!.Type);
                Assert.DoesNotContain("Private fixture description", balance.ToString());
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void MoneyReplyParserRetainsExtendedDetailsAndLegacyCompatibility()
        {
            var body = MoneyReplyBody(GridFixture.Agent, GridFixture.Session, 1234, transactionType: 5001);
            Assert.True(SimMessages.TryReadMoneyBalance(body, out var reply));
            Assert.Equal(5001, reply.Transaction!.Type);
            Assert.Equal(17, reply.Transaction.Amount);
            Assert.True(reply.Transaction.SourceIsGroup);
            Assert.False(reply.Transaction.DestinationIsGroup);
            Assert.Equal(GridFixture.Session, reply.Transaction.DestinationId);
            Assert.DoesNotContain("Private item description", reply.Transaction.ToString());
            Assert.False(SimMessages.TryReadMoneyBalance(body.AsSpan(0, body.Length - 1), out _));
            var legacy = MoneyReplyBody(GridFixture.Agent, Guid.Empty, 1234, extended: false);
            Assert.True(SimMessages.TryReadMoneyBalance(legacy, out var old));
            Assert.Null(old.Transaction);
            Assert.False(SimMessages.TryReadMoneyBalance(body.Concat(new byte[] { 0 }).ToArray(), out _));
        }

        private static byte[] MoneyReplyBody(Guid agentId, Guid transactionId, int amount, bool success = true, bool extended = true, int transactionType = 0)
        {
            using var body = new MemoryStream();
            using var writer = new BinaryWriter(body);
            writer.Write(agentId.ToByteArray(bigEndian: true));
            writer.Write(transactionId.ToByteArray(bigEndian: true));
            writer.Write(success);
            writer.Write(amount);
            writer.Write(512);
            writer.Write(128);
            WriteMoneyString(writer, "Private fixture description");
            if (extended == true)
            {
                writer.Write(transactionType);
                writer.Write(Guid.Empty.ToByteArray(bigEndian: true));
                writer.Write(true);
                writer.Write(GridFixture.Session.ToByteArray(bigEndian: true));
                writer.Write(false);
                writer.Write(17);
                WriteMoneyString(writer, "Private item description");
            }
            return body.ToArray();
        }

        private static void WriteMoneyString(BinaryWriter writer, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            writer.Write((byte)(bytes.Length + 1));
            writer.Write(bytes);
            writer.Write((byte)0);
        }
    }
}
