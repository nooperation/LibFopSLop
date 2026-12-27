using System.Buffers.Binary;
using System.Numerics;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task LinkingRejectsOtherOwnersAndAlreadyLinkedInputRoots(bool alreadyLinked)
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
                var childId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                var position = new Vector3(120, 130, 25);
                var root = ObjectFull(43, s_objectId, position, ObjectFlags.None);
                var child = ObjectFull(44, childId, position + Vector3.UnitX, ObjectFlags.None, parentLocalId: alreadyLinked == true ? 43u : 0);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, root);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, child);
                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == childId);
                var link = client.Objects.LinkAsync(s_objectId, [childId], token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 106, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, root);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                var owner = alreadyLinked == true ? GridFixture.Agent : Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
                grid.Simulator.Send(MessageId.ObjectProperties, 108, ObjectPropertiesBody(childId, owner, "Child"));
                if (alreadyLinked == true)
                {
                    await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                    grid.Simulator.Send(MessageId.ObjectUpdate, 109, child);
                }

                var error = await Assert.ThrowsAsync<ObjectException>(() => link);
                Assert.Equal(alreadyLinked == true ? "LinkRequiresRootObjects" : "ObjectNotOwned", error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("cross-region")]
        [InlineData("permanent")]
        public async Task LinkingRejectsCrossRegionAndPermanentEnforcedRoots(string outcome)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            var neighbourId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 120, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 121, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);

                var flags = ObjectFlags.CanModify;
                var neighborFlags = flags | (outcome == "permanent" ? ObjectFlags.AffectsNavigation : ObjectFlags.None);
                grid.Simulator.Send(MessageId.ObjectUpdate, 122, ObjectFull(43, s_objectId, new Vector3(10, 20, 25), flags));
                grid.Neighbor.Send(MessageId.ObjectUpdate, 123, ObjectFull(44, neighbourId, new Vector3(10, 20, 25), neighborFlags, regionHandle: NeighborHandle), PacketFlags.Reliable);
                // The two circuits deliver in either order; consume both events without discarding one.
                var seen = new HashSet<Guid>();
                while (seen.Count < 2)
                {
                    var changed = await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == s_objectId || value.Object.Id == neighbourId);
                    seen.Add(changed.Object.Id);
                }

                var link = client.Objects.LinkAsync(s_objectId, [neighbourId], token);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 124, ObjectFull(43, s_objectId, new Vector3(10, 20, 25), flags));
                await grid.Neighbor.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Neighbor.Send(MessageId.ObjectUpdate, 125, ObjectFull(44, neighbourId, new Vector3(10, 20, 25), neighborFlags, regionHandle: NeighborHandle), PacketFlags.Reliable);
                var error = await Assert.ThrowsAsync<ObjectException>(() => link);
                Assert.Equal(outcome == "permanent" ? "ObjectLinkPermanentEnforced" : "ObjectLinkCrossRegion", error.Code);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LinkingAndUnlinkingRequireParentReadbackAndUseRootFirstUnencodedPackets()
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
                var childId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                var rootPosition = new Vector3(120, 130, 25);
                var childPosition = rootPosition + Vector3.UnitX;
                var root = ObjectFull(43, s_objectId, rootPosition, ObjectFlags.None);
                var child = ObjectFull(44, childId, childPosition, ObjectFlags.None);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, root);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, child);
                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == childId);
                var link = client.Objects.LinkAsync(s_objectId, [childId], token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 106, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, root);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 108, ObjectPropertiesBody(childId, GridFixture.Agent, "Child"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 109, child);
                var packet = await grid.Simulator.ExpectAsync(MessageId.ObjectLink, token);
                Assert.True((packet.Flags & PacketFlags.Reliable) != 0);
                Assert.False((packet.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(41, packet.Body.Length);
                Assert.Equal((byte)2, packet.Body[32]);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(33)));
                Assert.Equal(44u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(37)));
                grid.Simulator.Ack(110, packet.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 111, root);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.False(link.IsCompleted);
                var linkedChild = ObjectFull(44, childId, Vector3.UnitX, ObjectFlags.None, parentLocalId: 43);
                grid.Simulator.Send(MessageId.ObjectUpdate, 112, linkedChild);
                var linked = await link;
                Assert.Equal(s_objectId, linked.Root.Id);
                Assert.Equal(43u, linked.RequestedParts[1].ParentLocalId);

                var unlink = client.Objects.UnlinkAsync([childId], token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 113, ObjectPropertiesBody(childId, GridFixture.Agent, "Child"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 114, linkedChild);
                var delink = await grid.Simulator.ExpectAsync(MessageId.ObjectDelink, token);
                Assert.False((delink.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(44u, BinaryPrimitives.ReadUInt32LittleEndian(delink.Body.AsSpan(33)));
                grid.Simulator.Ack(115, delink.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.False(unlink.IsCompleted);
                grid.Simulator.Send(MessageId.ObjectUpdate, 116, child);
                var detached = Assert.Single(await unlink);
                Assert.Equal(0u, detached.ParentLocalId);
                Assert.Equal(childPosition, detached.Position);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task UnlinkingALinksetNamesEveryPart()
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
                Guid[] children = [Guid.NewGuid(), Guid.NewGuid()];
                var position = new Vector3(120, 130, 25);
                const ObjectFlags Flags = ObjectFlags.OwnedByYou | ObjectFlags.CanModify;
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, Flags));
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(44, children[0], Vector3.UnitX, Flags, parentLocalId: 43));
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(45, children[1], Vector3.UnitY, Flags, parentLocalId: 43));
                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == children[1]);

                var unlink = client.Objects.UnlinkLinksetAsync(s_objectId, token);
                var delink = await grid.Simulator.ExpectAsync(MessageId.ObjectDelink, token);
                Assert.Equal((byte)3, delink.Body[32]);
                Assert.Equal([43u, 44u, 45u], Enumerable.Range(0, 3).Select(index => BinaryPrimitives.ReadUInt32LittleEndian(delink.Body.AsSpan(33 + index * 4))));
                grid.Simulator.Ack(107, delink.Sequence);

                // One part is still linked: not done yet
                grid.Simulator.Send(MessageId.ObjectUpdate, 108, ObjectFull(44, children[0], position + Vector3.UnitX, Flags));
                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == children[0] && value.Object.ParentLocalId == 0);
                grid.Clock.Advance(TimeSpan.FromMilliseconds(250));
                Assert.False(unlink.IsCompleted);

                grid.Simulator.Send(MessageId.ObjectUpdate, 109, ObjectFull(45, children[1], position + Vector3.UnitY, Flags));
                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == children[1] && value.Object.ParentLocalId == 0);
                while (unlink.IsCompleted == false)
                {
                    grid.Clock.Advance(TimeSpan.FromMilliseconds(250));
                    await Task.Delay(10, token);
                }

                Assert.Equal([s_objectId, .. children], (await unlink).Select(static part => part.Id));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DelinkConvertsNonePhysicsShapeToConvexHullBeforeUnlinking()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.ObjectPhysicsHandler = async (request, ct) =>
            {
                var body = XDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var ids = body.Descendants("uuid").Select(value => value.Value).ToArray();
                var childId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                Assert.Contains(ids, value => Guid.Parse(value) == childId);
                return GridFixture.Ok($"<llsd><map><key>{childId:D}</key><map>" +
                    "<key>PhysicsShapeType</key><integer>1</integer><key>Density</key><real>1000</real>" +
                    "<key>Friction</key><real>0.6</real><key>Restitution</key><real>0.5</real>" +
                    "<key>GravityMultiplier</key><real>1</real></map></map></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var childId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                var position = new Vector3(120, 130, 25);
                var flags = ObjectFlags.OwnedByYou | ObjectFlags.CanModify;
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, flags));
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(44, childId, Vector3.UnitX, flags, parentLocalId: 43));
                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == childId);
                var unlink = client.Objects.UnlinkAsync([childId], token);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(44, childId, Vector3.UnitX, flags, parentLocalId: 43));
                var physics = await grid.Simulator.ExpectAsync(MessageId.ObjectFlagUpdate, token);
                Assert.Equal(58, physics.Body.Length);
                Assert.Equal(44u, BinaryPrimitives.ReadUInt32LittleEndian(physics.Body.AsSpan(32)));
                Assert.Equal((byte)2, physics.Body[41]); // ExtraPhysics.PhysicsShapeType = CONVEX_HULL
                grid.Simulator.Ack(107, physics.Sequence);
                var delink = await grid.Simulator.ExpectAsync(MessageId.ObjectDelink, token);
                Assert.Equal(44u, BinaryPrimitives.ReadUInt32LittleEndian(delink.Body.AsSpan(33)));
                grid.Simulator.Ack(108, delink.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 109, ObjectFull(44, childId, position + Vector3.UnitX, flags));
                var detached = Assert.Single(await unlink);
                Assert.Equal(0u, detached.ParentLocalId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
