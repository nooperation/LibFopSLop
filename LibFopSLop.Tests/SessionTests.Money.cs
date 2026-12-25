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
                if (timeout == true)
                {
                    // Only foreign/transaction replies arrive; no own pure reply completes the query.
                    grid.Simulator.Send(MessageId.MoneyBalanceReply, 1003, MoneyReplyBody(GridFixture.Session, Guid.Empty, 1));
                    grid.Simulator.Send(MessageId.MoneyBalanceReply, 1006, MoneyReplyBody(GridFixture.Agent, GridFixture.Session, 2));
                    // Wait until the transaction reply is applied before firing the deadline; advancing the fake
                    // clock first raced the receive loop under full-suite load. 1006 repeats 1004's transaction id,
                    // so it updates the balance without a notification event: wait on the state.
                    while (client.Money.ObservedBalance?.PacketSequence != 1006)
                    {
                        await Task.Delay(1, token);
                    }

                    grid.Clock.Advance(TimeSpan.FromSeconds(21));
                    Assert.Equal("MoneyBalanceConfirmationTimeout", (await Assert.ThrowsAsync<MoneyException>(() => lookup)).Code);
                    // The viewer applies transaction replies too, even though they never complete a pure balance query.
                    Assert.Equal(2, client.Money.ObservedBalance!.Amount);
                    return;
                }

                if (rejected == true)
                {
                    grid.Simulator.Send(MessageId.MoneyBalanceReply, 1005, MoneyReplyBody(GridFixture.Agent, Guid.Empty, 1234, success: false));
                    await ExpectEventAsync<MoneyBalanceUpdatedEvent>(reader, item => item.Balance.PacketSequence == 1005);
                    Assert.Equal("MoneyBalanceRequestRejected", (await Assert.ThrowsAsync<MoneyException>(() => lookup)).Code);
                    return;
                }

                // The viewer applies an out-of-order but newer-than-baseline reply; the lower sequence still completes.
                grid.Simulator.Send(MessageId.MoneyBalanceReply, 1003, MoneyReplyBody(GridFixture.Agent, Guid.Empty, 1));
                var lower = await ExpectEventAsync<MoneyBalanceUpdatedEvent>(reader, item => item.Balance.PacketSequence == 1003);
                Assert.Equal(1, lower.Balance.Amount);
                var balance = await lookup;
                Assert.Equal(1, balance.Amount);
                Assert.Equal(1, client.Money.ObservedBalance!.Amount);

                // A later reply still updates the cached state.
                grid.Simulator.Send(MessageId.MoneyBalanceReply, 1005, MoneyReplyBody(GridFixture.Agent, Guid.Empty, 1234));
                var latest = await ExpectEventAsync<MoneyBalanceUpdatedEvent>(reader, item => item.Balance.PacketSequence == 1005);
                Assert.Equal(1234, latest.Balance.Amount);
                balance = client.Money.ObservedBalance!;
                Assert.Equal(512, balance.LandCredit);
                Assert.Equal(128, balance.LandCommitted);
                Assert.Equal(0, balance.Transaction!.Type);
                Assert.DoesNotContain("Private fixture description", balance.ToString());
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EntryRequestsBalanceAndRepeatedTransactionsOnlyUpdateStateOnce()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var updates = client.Subscribe<MoneyBalanceUpdatedEvent>();
            await using var reader = updates.ReadAllAsync(token).GetAsyncEnumerator(token);
            var repeated = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                var startup = await grid.Simulator.ExpectAsync(MessageId.MoneyBalanceRequest, token);
                Assert.Equal(48, startup.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(startup.Body.AsSpan(0, 16), bigEndian: true));

                grid.Simulator.Send(MessageId.MoneyBalanceReply, 1000, MoneyReplyBody(GridFixture.Agent, repeated, 10));
                Assert.Equal(10, (await ExpectEventAsync<MoneyBalanceUpdatedEvent>(reader, _ => true)).Balance.Amount);

                // A repeated transaction still refreshes the balance but is not surfaced as a second notification.
                grid.Simulator.Send(MessageId.MoneyBalanceReply, 1001, MoneyReplyBody(GridFixture.Agent, repeated, 11));
                grid.Simulator.Send(MessageId.StartPingCheck, 1003, [1, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.Equal(11, client.Money.ObservedBalance!.Amount);

                grid.Simulator.Send(MessageId.MoneyBalanceReply, 1002, MoneyReplyBody(GridFixture.Agent, Guid.NewGuid(), 12));
                var next = await ExpectEventAsync<MoneyBalanceUpdatedEvent>(reader, _ => true);
                Assert.Equal(12, next.Balance.Amount);
                Assert.Equal(12, client.Money.ObservedBalance!.Amount);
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

        [Fact]
        public async Task GiftTransferSendsTheViewerBodyAndMatchesTheBalanceReply()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var recipient = new Guid("0a0b0c0d-1111-2222-3333-444455556666");
                var giving = client.Money.GiveAsync(recipient, 17, "LibFopSLop test gift", token);
                var request = await grid.Simulator.ExpectAsync(MessageId.MoneyTransferRequest, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(recipient, new Guid(request.Body.AsSpan(48, 16), bigEndian: true));
                Assert.Equal(0, request.Body[64]);
                Assert.Equal(17, BitConverter.ToInt32(request.Body, 65));
                Assert.Equal(0, request.Body[69]);
                Assert.Equal(0, request.Body[70]);
                Assert.Equal(5001, BitConverter.ToInt32(request.Body, 71));
                var descriptionSize = request.Body[75];
                Assert.Equal("LibFopSLop test gift", System.Text.Encoding.UTF8.GetString(request.Body, 76, descriptionSize - 1));

                var transactionId = Guid.NewGuid();
                grid.Simulator.Send(MessageId.MoneyBalanceReply, 106, MoneyReplyBody(GridFixture.Agent, transactionId, 17, success: true, extended: true, transactionType: 5001), PacketFlags.Reliable);
                var balance = await giving;
                Assert.True(balance.Success);
                Assert.Equal(17, balance.Transaction?.Amount);
                Assert.Equal(5001, balance.Transaction?.Type);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
        [Fact]
        public async Task GroupGiftAndObjectPayUseTheirViewerFlagsAndFailuresSurface()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var group = Guid.NewGuid();
            var recipient = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                var giving = client.Money.GiveToGroupAsync(group, 17, "group gift", token);
                var groupRequest = await grid.Simulator.ExpectAsync(MessageId.MoneyTransferRequest, token);
                Assert.Equal(group, new Guid(groupRequest.Body.AsSpan(48, 16), bigEndian: true));
                Assert.Equal(2, groupRequest.Body[64]);
                Assert.Equal(5001, BitConverter.ToInt32(groupRequest.Body, 71));
                grid.Simulator.Send(MessageId.MoneyBalanceReply, 105, MoneyReplyBody(GridFixture.Agent, Guid.NewGuid(), 17, transactionType: 5001));
                Assert.True((await giving).Success);

                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var changeReader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, new System.Numerics.Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(changeReader, _ => true);
                var paying = client.Money.PayObjectAsync(s_objectId, 7, "object pay", token);
                var objectRequest = await grid.Simulator.ExpectAsync(MessageId.MoneyTransferRequest, token);
                Assert.Equal(s_objectId, new Guid(objectRequest.Body.AsSpan(48, 16), bigEndian: true));
                Assert.Equal(0, objectRequest.Body[64]);
                Assert.Equal(5008, BitConverter.ToInt32(objectRequest.Body, 71));
                grid.Simulator.Send(MessageId.MoneyBalanceReply, 107, MoneyReplyBody(GridFixture.Agent, Guid.NewGuid(), 7, transactionType: 5008, transactionAmount: 7));
                Assert.True((await paying).Success);

                // Paying an object asks for its owner while somebody is muted; paying a muted resident unmutes them at once
                await client.Chat.AddServerMuteAsync(recipient, "Muted Payee", ObjectMuteType.Agent, cancellationToken: token);
                using var unmuted = client.Subscribe<MuteListAutoRemovedEvent>();
                await using var unmutedReader = unmuted.ReadAllAsync(token).GetAsyncEnumerator(token);
                var payingAgain = client.Money.PayObjectAsync(s_objectId, 6, "object pay", token);
                var ownerRequest = await grid.Simulator.ExpectAsync(MessageId.RequestObjectPropertiesFamily, token);
                Assert.Equal(ObjectRequestFlags.Pay, BitConverter.ToUInt32(ownerRequest.Body, 32));
                grid.Simulator.Send(MessageId.MoneyBalanceReply, 109, MoneyReplyBody(GridFixture.Agent, Guid.NewGuid(), 7, transactionType: 5008, transactionAmount: 6));
                Assert.True((await payingAgain).Success);

                var failing = client.Money.GiveAsync(recipient, 7, "rejected gift", token);
                await grid.Simulator.ExpectAsync(MessageId.MoneyTransferRequest, token);
                grid.Simulator.Send(MessageId.MoneyBalanceReply, 108, MoneyReplyBody(GridFixture.Agent, Guid.NewGuid(), 7, success: false, transactionType: 5001, transactionAmount: 7));
                var failure = await Assert.ThrowsAsync<MoneyException>(() => failing);
                Assert.Equal("MoneyTransferFailed", failure.Code);
                var automatic = await ExpectEventAsync<MuteListAutoRemovedEvent>(unmutedReader, item => item.AgentId == recipient);
                Assert.Equal(MuteAutoRemoval.Money, automatic.Reason);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GiftAffordabilityUsesTheObservedBalanceBeforeSending()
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
                grid.Simulator.Send(MessageId.MoneyBalanceReply, 105, MoneyReplyBody(GridFixture.Agent, Guid.Empty, 5));
                await ExpectEventAsync<MoneyBalanceUpdatedEvent>(reader, _ => true);
                var failure = await Assert.ThrowsAsync<MoneyException>(() =>
                    client.Money.GiveAsync(Guid.NewGuid(), 17, "too much", token));
                Assert.Equal("InsufficientFunds", failure.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectBuySendsTheViewerBodyWithThePublishedSaleValues()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var group = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                using var active = client.Subscribe<ActiveGroupEvent>();
                await using var activeReader = active.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.AgentDataUpdate, 104, ActiveGroupBody(group, "Fixture Group", "Member", 0));
                await ExpectEventAsync<ActiveGroupEvent>(activeReader, _ => true);
                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var changeReader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(43, s_objectId, new System.Numerics.Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(changeReader, _ => true);
                var buying = client.Objects.BuyAsync(s_objectId, ObjectSaleType.Original, 7, cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ObjectBuy, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(group, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(Guid.Empty, new Guid(request.Body.AsSpan(48, 16), bigEndian: true));
                Assert.Equal(1, request.Body[64]);
                Assert.Equal(74, request.Body.Length);
                Assert.Equal(43u, BitConverter.ToUInt32(request.Body, 65));
                Assert.Equal((byte)ObjectSaleType.Original, request.Body[69]);
                Assert.Equal(7, BitConverter.ToInt32(request.Body, 70));

                grid.Simulator.Send(MessageId.MoneyBalanceReply, 106, MoneyReplyBody(GridFixture.Agent, Guid.NewGuid(), 7, success: true, extended: true, transactionType: 5000), PacketFlags.Reliable);
                var reply = await buying;
                Assert.True(reply.Success);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
        [Fact]
        public async Task ObjectBuyUsesTheObjectsFolderAndTheSelectionRoot()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var rootFolder = Guid.NewGuid();
            var objectsFolder = Guid.NewGuid();
            var login = new LibFopSLop.Protocol.Http.LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode, GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
            {
                Inventory = new LibFopSLop.Protocol.Http.LoginInventory(rootFolder, [new LibFopSLop.Protocol.Http.LoginInventoryFolder(objectsFolder, rootFolder, "Objects", 6, 1)]),
            };
            await using var client = grid.CreateClient(enableDisplayNames: false, login: login);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            var childId = Guid.Parse("aaaa0000-0000-0000-0000-000000000041");
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new System.Numerics.Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(44, childId, new System.Numerics.Vector3(121, 130, 25), ObjectFlags.None, parentLocalId: 43));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == childId);

                var buying = client.Objects.BuyAsync(childId, ObjectSaleType.Original, 7, cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ObjectBuy, token);
                Assert.Equal(objectsFolder, new Guid(request.Body.AsSpan(48, 16), bigEndian: true));
                Assert.Equal(43u, BitConverter.ToUInt32(request.Body, 65));
                grid.Simulator.Send(MessageId.MoneyBalanceReply, 106, MoneyReplyBody(GridFixture.Agent, Guid.NewGuid(), 7, success: true, extended: true, transactionType: 5000), PacketFlags.Reliable);
                Assert.True((await buying).Success);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] MoneyReplyBody(Guid agentId, Guid transactionId, int amount, bool success = true, bool extended = true, int transactionType = 0, int transactionAmount = 17)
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
                writer.Write(transactionAmount);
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
