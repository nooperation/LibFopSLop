using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData(PrimitiveKind.Cube)]
        [InlineData(PrimitiveKind.Cylinder)]
        [InlineData(PrimitiveKind.Sphere)]
        [InlineData(PrimitiveKind.Torus)]
        [InlineData(PrimitiveKind.Prism)]
        [InlineData(PrimitiveKind.Pyramid)]
        [InlineData(PrimitiveKind.Tetrahedron)]
        [InlineData(PrimitiveKind.CylinderHemi)]
        [InlineData(PrimitiveKind.Cone)]
        [InlineData(PrimitiveKind.ConeHemi)]
        [InlineData(PrimitiveKind.SphereHemi)]
        [InlineData(PrimitiveKind.Tube)]
        [InlineData(PrimitiveKind.Ring)]
        public async Task PrimitivePresetEditsRequireMatchingWholeShapeReadback(PrimitiveKind kind)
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
                var original = ObjectFull(43, s_objectId, position, ObjectFlags.None);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, original);
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var edit = client.Objects.SetPrimitiveKindAsync(s_objectId, kind, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, original);
                var update = await grid.Simulator.ExpectAsync(MessageId.ObjectShape, token);
                var confirmedBody = ObjectFull(43, s_objectId, position, ObjectFlags.None, kind: kind);
                Assert.Equal(60, update.Body.Length);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(33)));
                Assert.Equal(confirmedBody[120..143], update.Body[37..]);
                grid.Simulator.Ack(107, update.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.False(edit.IsCompleted);
                grid.Simulator.Send(MessageId.ObjectUpdate, 108, confirmedBody);
                Assert.Equal(kind, (await edit).Kind);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SculptedPrimitiveKindChangeClearsTheSculptThenSendsThePresetVolume()
        {
            // BT1: LLPanelObject drops the sculpt entry for any non-Sculpted base type (llpanelobject.cpp:1252-1257).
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
                var sculpted = ObjectFull(43, s_objectId, position, ObjectFlags.OwnedByYou,
                    shapeBytes: ShapeBytes(ObjectsClient.SculptBaseShape),
                    extraParams: ExtraParamsBlob((ushort)SimExtraParamType.Sculpt, SimMessages.EncodeSculpt(new SimSculptParams(ObjectsClient.DefaultSculptTexture, 1))));
                var unsculpted = ObjectFull(43, s_objectId, position, ObjectFlags.OwnedByYou,
                    shapeBytes: ShapeBytes(ObjectsClient.SculptBaseShape), extraParams: new byte[] { 0 });
                var cylinder = ObjectFull(43, s_objectId, position, ObjectFlags.OwnedByYou,
                    shapeBytes: ShapeBytes(ObjectController.PresetShapeParameters(PrimitiveKind.Cylinder)), extraParams: new byte[] { 0 });
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, sculpted);
                Assert.NotNull((await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true)).Object.ExtraParams?.Sculpt);

                var edit = client.Objects.SetPrimitiveKindAsync(s_objectId, PrimitiveKind.Cylinder, token);
                var current = sculpted;
                var sequence = 105u;
                var clears = 0;
                var cylinderShapes = 0;
                MessageId[] watched = [MessageId.ObjectSelect, MessageId.RequestMultipleObjects, MessageId.ObjectExtraParams, MessageId.ObjectShape];
                while (true)
                {
                    var next = grid.Simulator.ExpectAnyAsync(watched, token);
                    if (await Task.WhenAny(next, edit) == edit)
                    {
                        break;
                    }

                    var packet = await next;
                    switch (packet.Message)
                    {
                        case MessageId.ObjectSelect:
                            grid.Simulator.Send(MessageId.ObjectProperties, sequence++, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root"));
                            break;
                        case MessageId.ObjectExtraParams:
                            Assert.Equal((ushort)0x30, BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(37)));
                            Assert.Equal((byte)0, packet.Body[39]);
                            clears++;
                            current = unsculpted;
                            break;
                        case MessageId.ObjectShape when packet.Body[37] == 0x10 && packet.Body[38] == 0:
                            // Line path and circle profile: the cylinder preset, sent only after the sculpt was cleared.
                            Assert.Equal(1, clears);
                            cylinderShapes++;
                            current = cylinder;
                            break;
                        case MessageId.RequestMultipleObjects:
                            grid.Simulator.Send(MessageId.ObjectUpdate, sequence++, current);
                            break;
                    }
                }

                var confirmed = await edit;
                Assert.Equal(1, clears);
                Assert.Equal(1, cylinderShapes);
                Assert.Null(confirmed.ExtraParams?.Sculpt);
                Assert.Equal(PrimitiveKind.Cylinder, confirmed.Kind);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task PrimitivePresetEditsRejectUnsupportedCustomShapes()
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
                var body = ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(141), 5000);

                grid.Simulator.Send(MessageId.ObjectUpdate, 104, body);
                Assert.Null((await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true)).Object.Kind);
                var edit = client.Objects.SetPrimitiveKindAsync(s_objectId, PrimitiveKind.Cube, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, body);
                Assert.Equal("PrimitiveShapeNotSupported", (await Assert.ThrowsAsync<ObjectException>(() => edit)).Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CompressedRootShapeReadbackKeepsVolumeParametersForSculpts(bool sculpted)
        {
            var full = ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None);
            var shape = full[120..143];
            byte[] packedShape = [shape[0], .. shape[2..17], shape[1], .. shape[17..]];
            byte[] extra = sculpted == true ? [1, 0x30, 0, 17, 0, 0, 0, .. new byte[17]] : [0];
            var compressed = new byte[84 + extra.Length + packedShape.Length + sizeof(uint)];
            s_objectId.TryWriteBytes(compressed, bigEndian: true, out _);
            BinaryPrimitives.WriteUInt32LittleEndian(compressed.AsSpan(16), 43);
            compressed[20] = 9;
            compressed[21] = 0xAB;
            compressed[26] = (byte)ObjectMaterial.Wood;
            compressed[27] = (byte)ObjectClickAction.Sit;
            extra.CopyTo(compressed, 84);
            packedShape.CopyTo(compressed, 84 + extra.Length);
            var body = new byte[17 + compressed.Length];
            BinaryPrimitives.WriteUInt64LittleEndian(body, GridFixture.RegionHandle);
            body[10] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(11), (uint)ObjectFlags.OwnedByYou);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(15), checked((ushort)compressed.Length));
            compressed.CopyTo(body, 17);
            var packet = new Packet(MessageId.ObjectUpdateCompressed, 1, body, PacketFlags.None, []);
            Assert.True(SimMessages.TryReadSceneObjects(packet, GridFixture.RegionHandle, out var objects));
            var observed = Assert.Single(objects);
            Assert.Equal(s_objectId, observed.Id);
            Assert.Equal((byte)ObjectMaterial.Wood, observed.Material);
            Assert.Equal((byte)ObjectClickAction.Sit, observed.ClickAction);
            // The compressed update always packs the volume parameters before the texture entry,
            // sculpted or not; the sculpt extra parameter does not replace them.
            Assert.Equal(new SimPrimitiveShape(), observed.Shape);
        }

        [Fact]
        public void FullAndPackedShapeFieldOrdersPreserveQuantizedSignedParameters()
        {
            var full = Convert.FromHexString("2005341278566475FE03F6FBFCFDFE02FF34127856BC9A");
            byte[] packed = [full[0], .. full[2..17], full[1], .. full[17..]];
            Assert.True(SimMessages.TryReadPrimitiveShape(full, packed: false, out var fullShape));
            Assert.True(SimMessages.TryReadPrimitiveShape(packed, packed: true, out var packedShape));
            Assert.Equal(fullShape, packedShape);
            Assert.Equal((ushort)0x1234, fullShape!.PathBegin);
            Assert.Equal((byte)0xFE, fullShape.PathShearX);
            Assert.Equal((sbyte)-10, fullShape.PathTwist);
            Assert.Equal((ushort)0x9ABC, fullShape.ProfileHollow);
            Assert.False(SimMessages.TryReadPrimitiveShape(full[..^1], packed: false, out var truncated));
            Assert.Null(truncated);
        }
    }
}
