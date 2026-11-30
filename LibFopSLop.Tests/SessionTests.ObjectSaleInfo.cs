using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task SaleInfoRequiresOwnedModifiableRootAndMatchingPropertiesReadback()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            using var updates = client.Subscribe<ObjectSaleUpdatedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var receipts = updates.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var position = new Vector3(120, 130, 25);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var sale = new ObjectSale(ObjectSaleType.Copy, 150);
                var setting = client.Objects.SetSaleInfoAsync(s_objectId, sale, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(47, s_objectId, position, ObjectFlags.None));
                var packet = await grid.Simulator.ExpectAsync(MessageId.ObjectSaleInfo, token);
                Assert.True((packet.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(42, packet.Body.Length);
                Assert.Equal((byte)1, packet.Body[32]);
                Assert.Equal(47u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(33)));
                Assert.Equal((byte)ObjectSaleType.Copy, packet.Body[37]);
                Assert.Equal(150, BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(38)));
                grid.Simulator.Ack(107, packet.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                Assert.False(setting.IsCompleted);
                grid.Simulator.Send(MessageId.ObjectProperties, 108,
                    ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object", saleType: (byte)ObjectSaleType.Copy, salePrice: 150));
                // Switching from not-for-sale to for-sale also switches a default Touch click action to Buy.
                var click = await grid.Simulator.ExpectAsync(MessageId.ObjectClickAction, token);
                Assert.Equal(47u, BinaryPrimitives.ReadUInt32LittleEndian(click.Body.AsSpan(33)));
                Assert.Equal((byte)ObjectClickAction.Buy, click.Body[37]);
                grid.Simulator.Ack(109, click.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 110,
                    ObjectFull(47, s_objectId, position, ObjectFlags.None, clickAction: ObjectClickAction.Buy));
                var confirmed = await setting;
                Assert.Equal((byte)ObjectSaleType.Copy, confirmed.SaleType);
                Assert.Equal(150, confirmed.SalePrice);
                Assert.True(await receipts.MoveNextAsync());
                Assert.Equal((s_objectId, sale), (receipts.Current.ObjectId, receipts.Current.Sale));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task BatchSaleChangeSwitchesClickActionsForTheWholeLinkset()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            var childId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
            try
            {
                await grid.ConnectAsync(client, token);
                var position = new Vector3(120, 130, 25);
                var flags = ObjectFlags.OwnedByYou | ObjectFlags.CanModify | ObjectFlags.CanMove;
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, flags));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105,
                    ObjectFull(44, childId, position + Vector3.UnitX, flags, parentLocalId: 43));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == childId);

                var reading = client.Objects.GetPropertiesAsync(s_objectId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 106, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root"));
                Assert.Equal((byte)ObjectSaleType.NotForSale, (await reading).SaleType);

                var selling = client.Objects.SetSaleInfosAsync([s_objectId], new ObjectSale(ObjectSaleType.Copy, 50), token);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, ObjectFull(43, s_objectId, position, flags));
                var salePacket = await grid.Simulator.ExpectAsync(MessageId.ObjectSaleInfo, token);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(salePacket.Body.AsSpan(33)));
                Assert.Equal((byte)ObjectSaleType.Copy, salePacket.Body[37]);
                grid.Simulator.Ack(108, salePacket.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 109,
                    ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root", saleType: (byte)ObjectSaleType.Copy, salePrice: 50));

                // Every prim in the linkset used a default click action, so both switch to Buy in one packet.
                var click = await grid.Simulator.ExpectAsync(MessageId.ObjectClickAction, token);
                Assert.Equal(2, click.Body[32]);
                Assert.Equal(new[] { 43u, 44u }, new[]
                {
                    BinaryPrimitives.ReadUInt32LittleEndian(click.Body.AsSpan(33)),
                    BinaryPrimitives.ReadUInt32LittleEndian(click.Body.AsSpan(38)),
                }.Order());
                Assert.Equal((byte)ObjectClickAction.Buy, click.Body[37]);
                Assert.Equal((byte)ObjectClickAction.Buy, click.Body[42]);
                grid.Simulator.Ack(110, click.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 111,
                    ObjectFull(43, s_objectId, position, flags, clickAction: ObjectClickAction.Buy));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 112,
                    ObjectFull(44, childId, position + Vector3.UnitX, flags, parentLocalId: 43, clickAction: ObjectClickAction.Buy));

                var confirmed = await selling;
                Assert.Equal((byte)ObjectSaleType.Copy, Assert.Single(confirmed).SaleType);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("child")]
        [InlineData("owner")]
        [InlineData("modify")]
        [InlineData("timeout")]
        public async Task SaleInfoRejectsChildrenNonOwnersAndUnconfirmedReadback(string outcome)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var position = new Vector3(120, 130, 25);
                var target = outcome == "child" ? Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee") : s_objectId;
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, ObjectFlags.None));
                if (outcome == "child")
                {
                    grid.Simulator.Send(MessageId.ObjectUpdate, 105,
                        ObjectFull(44, target, position + Vector3.UnitX, ObjectFlags.None, parentLocalId: 43));
                }

                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == target);
                var setting = client.Objects.SetSaleInfoAsync(target, new ObjectSale(ObjectSaleType.Original, 10), token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                var owner = outcome == "owner" ? Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff") : GridFixture.Agent;
                grid.Simulator.Send(MessageId.ObjectProperties, 106, ObjectPropertiesBody(target, owner, "Object", ownerMask: outcome == "modify" ? 0u : uint.MaxValue));
                if (outcome is "owner" or "modify")
                {
                    var error = await Assert.ThrowsAsync<ObjectException>(() => setting);
                    Assert.Equal(outcome == "owner" ? "ObjectNotOwned" : "ObjectNotModifiable", error.Code);
                    return;
                }

                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                var updated = outcome == "child"
                    ? ObjectFull(44, target, position + Vector3.UnitX, ObjectFlags.None, parentLocalId: 43)
                    : ObjectFull(47, target, position, ObjectFlags.None);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, updated);
                if (outcome == "child")
                {
                    Assert.Equal("SaleInfoRequiresRootObject", (await Assert.ThrowsAsync<ObjectException>(() => setting)).Code);
                    return;
                }

                var packet = await grid.Simulator.ExpectAsync(MessageId.ObjectSaleInfo, token);
                grid.Simulator.Ack(108, packet.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 109, ObjectPropertiesBody(target, owner, "Object"));
                while (grid.Clock.HasOneShotTimer(TimeSpan.FromMilliseconds(200)) == false)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                grid.Clock.Advance(TimeSpan.FromSeconds(20));
                Assert.Equal("ObjectSaleInfoReadbackTimeout", (await Assert.ThrowsAsync<ObjectException>(() => setting)).Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("empty-id")]
        [InlineData("undefined-type")]
        [InlineData("negative-price")]
        public async Task SaleInfoRejectsInvalidInputBeforeConnecting(string invalid)
        {
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            Assert.ThrowsAny<ArgumentException>(() =>
            {
                var sale = invalid switch
                {
                    "undefined-type" => new ObjectSale((ObjectSaleType)9, 0),
                    "negative-price" => new ObjectSale(ObjectSaleType.Copy, -1),
                    _ => new ObjectSale(ObjectSaleType.NotForSale, 0),
                };
                _ = client.Objects.SetSaleInfoAsync(invalid == "empty-id" ? Guid.Empty : s_objectId, sale, TestContext.Current.CancellationToken);
            });
        }
    }
}
