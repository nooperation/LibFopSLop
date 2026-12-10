using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public void ObjectExtraParamsMessageBodyMatchesTemplateBounds()
        {
            var data = SimMessages.EncodeLight(new SimLightParams(1, 2, 3, 4, 5, 6, 7));
            var body = SimMessages.ObjectExtraParams(GridFixture.Agent, GridFixture.Session, 43, SimExtraParamType.Light, true, data);
            Assert.Equal(61, body.Length);
            var blob = ExtraParamsBlob((ushort)SimExtraParamType.Light, data);
            Assert.True(SimMessages.TryReadExtraParams(blob, out var parsed));
            var row = ObjectFull(43, s_objectId, new Vector3(1, 2, 3), ObjectFlags.OwnedByYou, extraParams: blob);
            var packet = new Packet(MessageId.ObjectUpdate, 100, row, PacketFlags.None, []);
            Assert.True(SimMessages.TryReadSceneObjects(packet, GridFixture.RegionHandle, out var objects));
            Assert.Single(objects);
            Assert.Equal(parsed, objects[0].ExtraParams);
        }

        [Fact]
        public void ObjectExtraParamsRowsDecodeForEverySingleParameterType()
        {
            var cases = new (SimExtraParamType Type, byte[] Data)[]
            {
                (SimExtraParamType.Light, SimMessages.EncodeLight(new SimLightParams(9, 8, 7, 6, 5f, 4f, 3f))),
                (SimExtraParamType.Flexible, SimMessages.EncodeFlexible(
                    new SimFlexibleParams(2, 3.5f, 1.5f, -2f, 4f, new Vector3(0.1f, 0.2f, 0.3f)))),
                (SimExtraParamType.Sculpt, SimMessages.EncodeSculpt(new SimSculptParams(Guid.NewGuid(), 4))),
                (SimExtraParamType.ExtendedMesh, SimMessages.EncodeExtendedMesh(
                    new SimExtendedMeshParams(SimExtendedMeshParams.AnimatedMeshEnabled))),
                (SimExtraParamType.ReflectionProbe, SimMessages.EncodeReflectionProbe(
                    new SimReflectionProbeParams(12.5f, 64f, SimReflectionProbeParams.BoxVolume | SimReflectionProbeParams.Mirror))),
            };

            foreach (var (type, data) in cases)
            {
                var body = SimMessages.ObjectExtraParams(GridFixture.Agent, GridFixture.Session, 77, type, true, data);
                Assert.True(SimMessages.TryReadObjectExtraParams(body, out var rows));
                var row = Assert.Single(rows);
                Assert.Equal(77u, row.LocalId);
                Assert.Equal(type, row.Type);
                Assert.True(row.InUse);
                Assert.True(SimMessages.TryReadExtraParams(ExtraParamsBlob((ushort)type, data), out var expected));
                Assert.Equal(expected, row.Params);
            }

            var clearedBody = SimMessages.ObjectExtraParams(
                GridFixture.Agent,
                GridFixture.Session,
                78,
                SimExtraParamType.Light,
                false,
                SimMessages.EncodeLight(new SimLightParams(1, 2, 3, 4, 1f, 2f, 3f)));
            Assert.True(SimMessages.TryReadObjectExtraParams(clearedBody, out var cleared));
            Assert.False(Assert.Single(cleared).InUse);

            Assert.False(SimMessages.TryReadObjectExtraParams(clearedBody[..^1], out _));
        }

        [Fact]
        public async Task LightExtraParamSendsPackedColorAndConfirmsReadback()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var light = new ObjectLight(200, 100, 50, 255, 5, 90, 1.5f);
            var data = SimMessages.EncodeLight(new SimLightParams(light.Red, light.Green, light.Blue, light.Alpha, light.Radius, light.Cutoff, light.Falloff));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await ObserveRootAsync(grid, client, token, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                var edit = client.Objects.SetLightAsync(s_objectId, light, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root"));

                var request = await grid.Simulator.ExpectAsync(MessageId.ObjectExtraParams, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(61, request.Body.Length);
                Assert.Equal((byte)1, request.Body[32]);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(33)));
                Assert.Equal((ushort)0x20, BinaryPrimitives.ReadUInt16LittleEndian(request.Body.AsSpan(37)));
                Assert.Equal((byte)1, request.Body[39]);
                Assert.Equal(16u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(40)));
                Assert.Equal((byte)16, request.Body[44]);
                Assert.Equal(200, request.Body[45]);
                Assert.Equal(100, request.Body[46]);
                Assert.Equal(50, request.Body[47]);
                Assert.Equal(255, request.Body[48]);
                Assert.Equal(5f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(49)));
                Assert.Equal(90f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(53)));
                Assert.Equal(1.5f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(57)));

                var refresh = await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(refresh.Body.AsSpan(34)));
                grid.Simulator.Send(
                    MessageId.ObjectUpdate,
                    106,
                    ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou, extraParams: ExtraParamsBlob((ushort)SimExtraParamType.Light, data)));
                var confirmed = await edit;
                Assert.Equal(data.Length, SimMessages.EncodeLight(confirmed.ExtraParams!.Light!).Length);
                Assert.Equal(light, ToLight(confirmed.ExtraParams!.Light!));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task FlexibleExtraParamUsesQuantizedTenthsAndConfirmsDecodedValues()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var flexible = new ObjectFlexible(1, 2, 0.3f, 0.5f, new Vector3(0.1f, -0.2f, 0.3f), 1);
            var data = SimMessages.EncodeFlexible(new SimFlexibleParams(flexible.SimulateLod, flexible.Tension, flexible.AirFriction, flexible.Gravity, flexible.WindSensitivity, flexible.UserForce));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await ObserveRootAsync(grid, client, token, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                var edit = client.Objects.SetFlexibleAsync(s_objectId, flexible, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root"));
                var request = await grid.Simulator.ExpectAsync(MessageId.ObjectExtraParams, token);
                Assert.Equal((ushort)0x10, BinaryPrimitives.ReadUInt16LittleEndian(request.Body.AsSpan(37)));
                Assert.Equal((byte)1, request.Body[39]);
                Assert.Equal(16u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(40)));
                // Tension 1.0, drag 2.0, gravity 0.3 and wind 0.5 are stored in tenths.
                Assert.Equal((byte)10, request.Body[45]);
                Assert.Equal((byte)(20 | 0x80), request.Body[46]);
                Assert.Equal((byte)103, request.Body[47]);
                Assert.Equal((byte)5, request.Body[48]);

                var refresh = await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(
                    MessageId.ObjectUpdate,
                    106,
                    ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou, extraParams: ExtraParamsBlob((ushort)SimExtraParamType.Flexible, data)));
                var confirmed = await edit;
                var decoded = confirmed.ExtraParams!.Flexible!;
                Assert.Equal(1, decoded.SimulateLod);
                Assert.Equal(1f, decoded.Tension);
                Assert.Equal(2f, decoded.AirFriction);
                Assert.Equal(0.3f, MathF.Round(decoded.Gravity, 3));
                Assert.Equal(0.5f, decoded.WindSensitivity);
                Assert.Equal(new Vector3(0.1f, -0.2f, 0.3f), decoded.UserForce);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SculptAndLightImageExtraParamsSendTheirPackedFields()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var sculptTexture = Guid.Parse("11111111-2222-3333-4444-555555555555");
            var projectorTexture = Guid.Parse("66666666-7777-8888-9999-aaaaaaaaaaaa");
            var direction = new Vector3(0.5f, 0.25f, -1);
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var sculpt = new ObjectSculpt(sculptTexture, (byte)(3 | ObjectSculpt.MirrorFlag));
                await ObserveRootAsync(grid, client, token, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                var sculptEdit = client.Objects.SetSculptAsync(s_objectId, sculpt, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root"));
                var sculptRequest = await grid.Simulator.ExpectAsync(MessageId.ObjectExtraParams, token);
                Assert.Equal((ushort)0x30, BinaryPrimitives.ReadUInt16LittleEndian(sculptRequest.Body.AsSpan(37)));
                Assert.Equal(17u, BinaryPrimitives.ReadUInt32LittleEndian(sculptRequest.Body.AsSpan(40)));
                Assert.Equal(sculptTexture, new Guid(sculptRequest.Body.AsSpan(45, 16), bigEndian: true));
                Assert.Equal((byte)(3 | ObjectSculpt.MirrorFlag), sculptRequest.Body[61]);
                var sculptRefresh = await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(sculptRefresh.Body.AsSpan(34)));
                grid.Simulator.Send(
                    MessageId.ObjectUpdate,
                    106,
                    ObjectFull(
                        43,
                        s_objectId,
                        new Vector3(120, 130, 25),
                        ObjectFlags.OwnedByYou,
                        extraParams: ExtraParamsBlob((ushort)SimExtraParamType.Sculpt, SimMessages.EncodeSculpt(new SimSculptParams(sculptTexture, sculpt.SculptType)))));
                var sculptConfirmed = await sculptEdit;
                Assert.Equal(sculpt.TextureId, sculptConfirmed.ExtraParams!.Sculpt!.TextureId);
                Assert.Equal(sculpt.SculptType, sculptConfirmed.ExtraParams!.Sculpt!.SculptType);

                // Clearing the sculpt sends the parameter with InUse=false followed by the current ObjectShape.
                var clearSculpt = client.Objects.ClearSculptAsync(s_objectId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 109, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root"));
                var clearRequest = await grid.Simulator.ExpectAsync(MessageId.ObjectExtraParams, token);
                Assert.Equal((ushort)0x30, BinaryPrimitives.ReadUInt16LittleEndian(clearRequest.Body.AsSpan(37)));
                Assert.Equal((byte)0, clearRequest.Body[39]);
                var clearShape = await grid.Simulator.ExpectAsync(MessageId.ObjectShape, token);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(clearShape.Body.AsSpan(33)));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 110, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou, extraParams: new byte[] { 0 }));
                Assert.Null((await clearSculpt).ExtraParams!.Sculpt);

                var lightImageEdit = client.Objects.SetLightImageAsync(s_objectId, new ObjectLightImage(projectorTexture, direction), token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 111, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root"));
                var lightImageRequest = await grid.Simulator.ExpectAsync(MessageId.ObjectExtraParams, token);
                Assert.Equal((ushort)0x40, BinaryPrimitives.ReadUInt16LittleEndian(lightImageRequest.Body.AsSpan(37)));
                Assert.Equal(28u, BinaryPrimitives.ReadUInt32LittleEndian(lightImageRequest.Body.AsSpan(40)));
                Assert.Equal(projectorTexture, new Guid(lightImageRequest.Body.AsSpan(45, 16), bigEndian: true));
                Assert.Equal(
                    direction,
                    new Vector3(
                        BinaryPrimitives.ReadSingleLittleEndian(lightImageRequest.Body.AsSpan(61)),
                        BinaryPrimitives.ReadSingleLittleEndian(lightImageRequest.Body.AsSpan(65)),
                        BinaryPrimitives.ReadSingleLittleEndian(lightImageRequest.Body.AsSpan(69))));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(
                    MessageId.ObjectUpdate,
                    112,
                    ObjectFull(
                        43,
                        s_objectId,
                        new Vector3(120, 130, 25),
                        ObjectFlags.OwnedByYou,
                        extraParams: ExtraParamsBlob((ushort)SimExtraParamType.LightImage, SimMessages.EncodeLightImage(new SimLightImageParams(projectorTexture, direction)))));
                var lightImageConfirmed = await lightImageEdit;
                Assert.Equal(projectorTexture, lightImageConfirmed.ExtraParams!.LightImage!.TextureId);
                Assert.Equal(direction, lightImageConfirmed.ExtraParams!.LightImage!.Direction);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ClearingLightReusesTheObservedDataWithInUseFalse()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var data = SimMessages.EncodeLight(new SimLightParams(10, 20, 30, 40, 5, 0, 1));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await ObserveRootAsync(
                    grid,
                    client,
                    token,
                    ObjectFull(
                        43,
                        s_objectId,
                        new Vector3(120, 130, 25),
                        ObjectFlags.OwnedByYou,
                        extraParams: ExtraParamsBlob((ushort)SimExtraParamType.Light, data)));
                var clear = client.Objects.ClearLightAsync(s_objectId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root"));
                var request = await grid.Simulator.ExpectAsync(MessageId.ObjectExtraParams, token);
                Assert.Equal((byte)0, request.Body[39]);
                Assert.Equal(data, request.Body[45..61].ToArray());
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou, extraParams: new byte[] { 0 }));
                var confirmed = await clear;
                Assert.Null(confirmed.ExtraParams!.Light);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ExtraParamRequestsRejectInvalidValuesAndUnknownState()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var texture = Guid.Parse("11111111-2222-3333-4444-555555555555");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await ObserveRootAsync(grid, client, token, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Objects.SetLightAsync(s_objectId, new ObjectLight(1, 2, 3, 4, 25, 0, 1), token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Objects.SetFlexibleAsync(s_objectId, new ObjectFlexible(11, 2, 0, 0, Vector3.Zero), token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Objects.SetSculptAsync(s_objectId, new ObjectSculpt(texture, 0), token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Objects.SetSculptAsync(s_objectId, new ObjectSculpt(texture, 0x18), token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Objects.SetLightImageAsync(s_objectId, new ObjectLightImage(texture, new Vector3(float.NaN, 0, 0)), token));
                var missing = await Assert.ThrowsAsync<ObjectException>(() => client.Objects.ClearLightAsync(s_objectId, token));
                Assert.Equal("ObjectExtraParamsNotPresent", missing.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void ExtraParamCodecRoundTripsAndRejectsMalformedBlobs()
        {
            var light = new SimLightParams(1, 2, 3, 4, 5, 6, 7);
            Assert.True(SimMessages.TryReadExtraParams(ExtraParamsBlob((ushort)SimExtraParamType.Light, SimMessages.EncodeLight(light)), out var parsed));
            Assert.Equal(light, parsed.Light);

            var flexible = new SimFlexibleParams(2, 3, 4, -2, 6, new Vector3(1, 2, 3));
            Assert.True(SimMessages.TryReadExtraParams(ExtraParamsBlob((ushort)SimExtraParamType.Flexible, SimMessages.EncodeFlexible(flexible)), out parsed));
            Assert.Equal(3f, parsed.Flexible!.Tension);
            Assert.Equal(2, parsed.Flexible!.SimulateLod);

            var meshBytes = SimMessages.EncodeExtendedMesh(new SimExtendedMeshParams(SimExtendedMeshParams.AnimatedMeshEnabled));
            Assert.Equal(4, meshBytes.Length);
            Assert.True(SimMessages.TryReadExtraParams(ExtraParamsBlob((ushort)SimExtraParamType.ExtendedMesh, meshBytes), out parsed));
            Assert.Equal(new SimExtendedMeshParams(SimExtendedMeshParams.AnimatedMeshEnabled), parsed.ExtendedMesh);

            var probe = new SimReflectionProbeParams(50, 64, SimReflectionProbeParams.BoxVolume | SimReflectionProbeParams.Mirror);
            var probeBytes = SimMessages.EncodeReflectionProbe(probe);
            Assert.Equal(9, probeBytes.Length);
            Assert.True(SimMessages.TryReadExtraParams(ExtraParamsBlob((ushort)SimExtraParamType.ReflectionProbe, probeBytes), out parsed));
            Assert.Equal(probe, parsed.ReflectionProbe);

            Assert.True(SimMessages.TryReadExtraParams(new byte[] { 0 }, out var empty));
            Assert.True(empty.IsEmpty);

            var truncated = ExtraParamsBlob((ushort)SimExtraParamType.Light, SimMessages.EncodeLight(light));
            Assert.False(SimMessages.TryReadExtraParams(truncated[..^1], out _));
            var wrongLength = ExtraParamsBlob((ushort)SimExtraParamType.Sculpt, new byte[4]);
            Assert.True(SimMessages.TryReadExtraParams(wrongLength, out var ignored));
            Assert.Null(ignored.Sculpt);
        }

        private static async Task ObserveRootAsync(NameGrid grid, SecondLifeClient client, CancellationToken token, byte[] body)
        {
            using var updates = client.Subscribe<ObjectChangedEvent>();
            await using var reader = updates.ReadAllAsync(token).GetAsyncEnumerator(token);
            grid.Simulator.Send(MessageId.ObjectUpdate, 104, body);
            await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId);
        }

        private static ObjectLight ToLight(SimLightParams light)
        {
            return new ObjectLight(light.Red, light.Green, light.Blue, light.Alpha, light.Radius, light.Cutoff, light.Falloff);
        }

        private static byte[] ExtraParamsBlob(ushort type, byte[] data)
        {
            var blob = new byte[1 + sizeof(ushort) + sizeof(int) + data.Length];
            blob[0] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(blob.AsSpan(1), type);
            BinaryPrimitives.WriteInt32LittleEndian(blob.AsSpan(3), data.Length);
            data.CopyTo(blob, 7);
            return blob;
        }
    }
}
