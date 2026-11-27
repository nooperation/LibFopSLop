using System.Buffers.Binary;
using System.Numerics;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData("success")]
        [InlineData("delayed")]
        [InlineData("timeout")]
        [InlineData("cancel")]
        [InlineData("flags")]
        [InlineData("missing")]
        [InlineData("ownership")]
        [InlineData("reject")]
        [InlineData("none-physical")]
        [InlineData("none-root")]
        [InlineData("none-root-no-op")]
        public async Task ObjectPhysicsRequiresTypedReadbackAndPreservesUnspecifiedFieldsAndFlags(string outcome)
        {
            using var watchdog = Watchdog();
            var token = watchdog.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var readback = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = 0;
            grid.ObjectPhysicsHandler = async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal(LlsdXml.MediaType, request.Content!.Headers.ContentType?.MediaType);
                var xml = XDocument.Parse(await request.Content.ReadAsStringAsync(ct));
                Assert.Equal("object_ids", xml.Descendants("key").Single().Value);
                Assert.Equal(s_objectId.ToString("D"), xml.Descendants("uuid").Single().Value);
                if (++reads == 1 || (outcome == "delayed" && reads == 2))
                {
                    if (outcome == "reject")
                    {
                        return GridFixture.Ok("<llsd><map><key>error</key><map/></map></llsd>");
                    }
                    var density = outcome == "missing" ? "" : "<key>Density</key><real>1000</real>";
                    return GridFixture.Ok(PhysicsReply(outcome == "none-root-no-op" ? 1 : 0, 0.4f, density));
                }
                requested.TrySetResult();
                return await readback.Task.WaitAsync(ct);
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            const ObjectFlags Flags = ObjectFlags.Phantom | ObjectFlags.Temporary;
            var initialFlags = outcome == "none-physical" ? Flags | ObjectFlags.Physics : Flags;
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), initialFlags));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var shapeType = outcome is "none-physical" or "none-root" or "none-root-no-op" ? ObjectPhysicsShapeType.None : ObjectPhysicsShapeType.ConvexHull;
                var editing = client.Objects.SetPhysicsAsync(s_objectId, new ObjectPhysicsChange(ShapeType: shapeType, Friction: outcome == "none-root-no-op" ? null : 0.65f), cancellation.Token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, outcome == "ownership" ? Guid.Empty : GridFixture.Agent, "Object"));
                if (outcome == "ownership")
                {
                    Assert.Equal("ObjectNotOwned", (await Assert.ThrowsAsync<ObjectException>(() => editing)).Code);
                    Assert.Equal(0, reads);
                    return;
                }
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(47, s_objectId, new Vector3(120, 130, 25), initialFlags));
                if (outcome is "none-physical" or "none-root" or "none-root-no-op")
                {
                    Assert.Equal("WorldRootCannotUseNoneShape", (await Assert.ThrowsAsync<ObjectException>(() => editing)).Code);
                    return;
                }
                if (outcome == "reject")
                {
                    Assert.Equal(GridErrorCode.ObjectPhysicsRequestRejected, (await Assert.ThrowsAsync<GridException>(() => editing)).Code);
                    return;
                }
                if (outcome == "missing")
                {
                    Assert.Equal("ObjectPhysicsMaterialFieldsUnavailable", (await Assert.ThrowsAsync<ObjectException>(() => editing)).Code);
                    return;
                }
                var packet = await grid.Simulator.ExpectAsync(MessageId.ObjectFlagUpdate, token);
                Assert.True((packet.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(58, packet.Body.Length);
                Assert.Equal(47u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(32)));
                Assert.Equal(new byte[] { 0, 1, 1, 0, 1, 2 }, packet.Body.AsSpan(36, 6).ToArray());
                Assert.Equal(1000f, BinaryPrimitives.ReadSingleLittleEndian(packet.Body.AsSpan(42)));
                Assert.Equal(0.65f, BinaryPrimitives.ReadSingleLittleEndian(packet.Body.AsSpan(46)));
                Assert.Equal(0.3f, BinaryPrimitives.ReadSingleLittleEndian(packet.Body.AsSpan(50)));
                Assert.Equal(1f, BinaryPrimitives.ReadSingleLittleEndian(packet.Body.AsSpan(54)));
                grid.Simulator.Ack(107, packet.Sequence);
                Assert.False(editing.IsCompleted);
                if (outcome == "delayed")
                {
                    while (grid.Clock.HasOneShotTimer(TimeSpan.FromMilliseconds(200)) == false)
                    {
                        token.ThrowIfCancellationRequested();
                        await Task.Yield();
                    }
                    grid.Clock.Advance(TimeSpan.FromMilliseconds(200));
                }
                await requested.Task.WaitAsync(token);
                if (outcome == "cancel")
                {
                    cancellation.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => editing);
                    return;
                }
                if (outcome == "timeout")
                {
                    grid.Clock.Advance(TimeSpan.FromSeconds(21));
                    Assert.Equal("ObjectPhysicsReadbackTimeout", (await Assert.ThrowsAsync<ObjectException>(() => editing)).Code);
                    return;
                }
                readback.SetResult(GridFixture.Ok(PhysicsReply(2, 0.65f)));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 108, ObjectFull(47, s_objectId, new Vector3(120, 130, 25), outcome == "flags" ? ObjectFlags.None : Flags));
                if (outcome == "flags")
                {
                    Assert.Equal("ObjectPhysicsBehaviorPreservationUnconfirmed", (await Assert.ThrowsAsync<ObjectException>(() => editing)).Code);
                    return;
                }
                var result = await editing.WaitAsync(token);
                Assert.Equal(new ObjectPhysicsSnapshot(s_objectId, ObjectPhysicsShapeType.ConvexHull, 1000, 0.65f, 0.3f, 1), result);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectMaterialEditsPreserveViewerOpaqueFlagsAndExposeBaseMaterialSeparately()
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
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None, material: (ObjectMaterial)0xA3));
                var initial = await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                Assert.Equal(ObjectMaterial.Wood, initial.Object.Material);
                Assert.Equal((byte)0xA0, initial.Object.MaterialFlags);
                var editing = client.Objects.SetMaterialAsync(s_objectId, ObjectMaterial.Metal, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None, material: (ObjectMaterial)0xA3));
                var packet = await grid.Simulator.ExpectAsync(MessageId.ObjectMaterial, token);
                Assert.Equal(0xA1, packet.Body[37]);
                grid.Simulator.Ack(107, packet.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 108, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None, material: (ObjectMaterial)0xA1));
                var result = await editing.WaitAsync(token);
                Assert.Equal(ObjectMaterial.Metal, result.Material);
                Assert.Equal((byte)0xA0, result.MaterialFlags);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("shape-only")]
        [InlineData("invalid-shape")]
        [InlineData("invalid-real")]
        public void ObjectPhysicsParserPreservesUnknownFieldsAndRejectsMalformedValues(string variant)
        {
            var xml = PhysicsReply(variant == "invalid-shape" ? 7 : 0, 0.4f, "");
            if (variant == "invalid-real")
            {
                xml = xml.Replace("<real>0.4</real>", "<real>NaN</real>");
            }
            var map = InventoryAis.Map(LlsdXml.Read(XDocument.Parse(xml)));
            var value = InventoryAis.Field(map, s_objectId.ToString("D"));
            if (variant == "shape-only")
            {
                Assert.Null(GridHttp.ReadObjectPhysicsData(value, 200).Density);
                return;
            }
            Assert.Equal(GridErrorCode.InvalidCapabilityResponse, Assert.Throws<GridException>(() => GridHttp.ReadObjectPhysicsData(value, 200)).Code);
        }

        [Theory]
        [InlineData(float.NaN)]
        [InlineData(-1)]
        [InlineData(256)]
        public async Task ObjectPhysicsRejectsInvalidFrictionBeforeConnecting(float value)
        {
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            Assert.Throws<ArgumentOutOfRangeException>(() =>
            {
                _ = client.Objects.SetPhysicsAsync(s_objectId, new ObjectPhysicsChange(Friction: value), TestContext.Current.CancellationToken);
            });
        }

        private static string PhysicsReply(int shape, float friction, string density = "<key>Density</key><real>1000</real>")
        {
            var value = friction.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return $"""
                <llsd><map><key>{s_objectId:D}</key><map><key>PhysicsShapeType</key><integer>{shape}</integer>
                {density}<key>Friction</key><real>{value}</real><key>Restitution</key><real>0.3</real>
                <key>GravityMultiplier</key><real>1</real></map></map></llsd>
                """;
        }

        [Theory]
        [InlineData(43u)]
        [InlineData(0xF0000001u)]
        public async Task ObjectPhysicsQueueRepliesRequireKnownLocalIdentityAndValidTypedFields(uint localId)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            using var physics = client.Subscribe<ObjectPhysicsPropertiesChangedEvent>();
            using var diagnostics = client.Subscribe<EventQueueDiagnosticEvent>();
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var physicsReader = physics.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var diagnosticReader = diagnostics.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var body = ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None);
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(11), localId);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, body);
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, _ => true);
                string Reply(int shape)
                {
                    return $"""
                        <map><key>message</key><string>ObjectPhysicsProperties</string><key>body</key><map>
                        <key>ObjectData</key><array><map><key>LocalID</key><integer>{unchecked((int)localId)}</integer><key>PhysicsShapeType</key><integer>{shape}</integer>
                        <key>Density</key><real>1000</real><key>Friction</key><real>0.4</real>
                        <key>Restitution</key><real>0.3</real><key>GravityMultiplier</key><real>1</real></map></array></map></map>
                        """;
                }
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1, Reply(7)));
                await ExpectEventAsync<EventQueueDiagnosticEvent>(diagnosticReader, item => item.Code == "MalformedObjectPhysicsProperties");
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(2, Reply(2)));
                var reply = await ExpectEventAsync<ObjectPhysicsPropertiesChangedEvent>(physicsReader, _ => true);
                Assert.Equal(new ObjectPhysicsSnapshot(s_objectId, ObjectPhysicsShapeType.ConvexHull, 1000, 0.4f, 0.3f, 1), reply.Physics);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
