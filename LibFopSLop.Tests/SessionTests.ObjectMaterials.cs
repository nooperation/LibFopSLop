using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData("1", true)]
        [InlineData("t", true)]
        [InlineData("T", true)]
        [InlineData("TRUE", true)]
        [InlineData("0", false)]
        [InlineData("f", false)]
        [InlineData("F", false)]
        [InlineData("False", false)]
        public void LlsdNotationReadsEveryFormOfABoolean(string text, bool expected)
        {
            Assert.True(LlsdNotation.TryRead("{'ds':" + text + ",'n':i1}", out var value));
            var map = Assert.IsType<LlsdXml.Map>(value);
            Assert.Equal(expected, Assert.IsType<LlsdXml.Scalar<bool>>(map.Entries["ds"]).Data);
            Assert.Equal(2, map.Entries.Count);
        }

        [Fact]
        public void LlsdNotationReadsSizedStringsAddressesAndByteEscapes()
        {
            Assert.True(LlsdNotation.TryRead("[s(5)\"é\"ab\",l\"https://example.com/a\",'\\x41\\'']", out var value));
            var items = Assert.IsType<LlsdXml.Array>(value).Items;
            Assert.Equal("é\"ab", Assert.IsType<LlsdXml.Scalar<string>>(items[0]).Data);
            Assert.Equal(new Uri("https://example.com/a"), Assert.IsType<LlsdXml.Scalar<Uri>>(items[1]).Data);
            Assert.Equal("A'", Assert.IsType<LlsdXml.Scalar<string>>(items[2]).Data);
            Assert.True(LlsdNotation.TryRead("s(0)''", out _));
            foreach (var broken in new[] { "s", "s(", "s(9)\"ab\"", "s(1)\"ab\"", "s(-1)\"\"", "s(1)", "s(1)\"", "'\\x4'", "tru", "l", "2" })
            {
                Assert.False(LlsdNotation.TryRead(broken, out _), broken);
            }
        }

        [Theory]
        [InlineData("i9", 9u)]
        [InlineData("i-2", 4294967294u)]
        public async Task ARegionsMaterialOverrideWithADoubleSidedSettingIsRead(string id, uint localId)
        {
            // Copied from Sandbox Island, 2026-12-25, apart from the id
            var notation = "{'id':" + id + ",'od':[{'ac':r0.5,'am':i0,'bc':[r0.5,r1,r1,r1],'ds':0,'ec':[r1.19209e-07,r0,r0],'mf':r0.2,'rf':r1}],'te':[i0]}";
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<ObjectMaterialOverrideEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.GenericStreamingMessage, 121, StreamingBody(SimMessages.GenericStreamingGltfMaterialOverride, notation), PacketFlags.None);
                var change = await ExpectEventAsync<ObjectMaterialOverrideEvent>(reader, item => item.LocalId == localId);
                var face = Assert.Single(change.Faces);
                Assert.False(face.DoubleSided);
                Assert.Equal(0.2, face.MetallicFactor);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void LlsdNotationParsesTheViewerShapes()
        {
            Assert.True(LlsdNotation.TryRead("i-12", out var integer));
            Assert.Equal(-12, Assert.IsType<LlsdXml.Scalar<int>>(integer).Data);
            Assert.True(LlsdNotation.TryRead("r0.75", out var real));
            Assert.Equal(0.75, Assert.IsType<LlsdXml.Scalar<double>>(real).Data);
            Assert.True(LlsdNotation.TryRead(""" "two\nlines" """, out var text));
            Assert.Equal("two\nlines", Assert.IsType<LlsdXml.Scalar<string>>(text).Data);
            Assert.True(LlsdNotation.TryRead("u\"11111111-2222-3333-4444-555555555555\"", out var uuid));
            Assert.Equal(Guid.Parse("11111111-2222-3333-4444-555555555555"), Assert.IsType<LlsdXml.Scalar<Guid>>(uuid).Data);
            Assert.True(LlsdNotation.TryRead("true", out var boolean));
            Assert.True(Assert.IsType<LlsdXml.Scalar<bool>>(boolean).Data);
            Assert.True(LlsdNotation.TryRead("!", out var undefined));
            Assert.IsType<LlsdXml.Undefined>(undefined);

            Assert.True(LlsdNotation.TryRead("b16\"00000201\"", out var hexBinary));
            Assert.Equal(new byte[] { 0, 0, 2, 1 }, Assert.IsType<LlsdXml.Scalar<ReadOnlyMemory<byte>>>(hexBinary).Data.ToArray());
            Assert.True(LlsdNotation.TryRead("b64\"AQID\"", out var base64Binary));
            Assert.Equal(new byte[] { 1, 2, 3 }, Assert.IsType<LlsdXml.Scalar<ReadOnlyMemory<byte>>>(base64Binary).Data.ToArray());
            Assert.True(LlsdNotation.TryRead("b(2)\"AB\"", out var rawBinary));
            Assert.Equal(new byte[] { 65, 66 }, Assert.IsType<LlsdXml.Scalar<ReadOnlyMemory<byte>>>(rawBinary).Data.ToArray());
            Assert.False(LlsdNotation.TryRead("b16\"0\"", out _));
            Assert.False(LlsdNotation.TryRead("b64\"!\"", out _));

            Assert.True(LlsdNotation.TryRead("""{id:i3,te:[i0,i2],od:[{bc:[r1,r0,r0,r1],mf:r0.25,rf:r0.5,tex:[u"11111111-2222-3333-4444-555555555555"]},!]}""", out var value));
            var map = Assert.IsType<LlsdXml.Map>(value);
            Assert.Equal(3, Assert.IsType<LlsdXml.Scalar<int>>(map.Entries["id"]).Data);
            var faces = Assert.IsType<LlsdXml.Array>(map.Entries["te"]);
            Assert.Equal(2, faces.Items.Count);
            var overrides = Assert.IsType<LlsdXml.Array>(map.Entries["od"]);
            var first = Assert.IsType<LlsdXml.Map>(overrides.Items[0]);
            Assert.Equal(0.25, Assert.IsType<LlsdXml.Scalar<double>>(first.Entries["mf"]).Data);

            Assert.False(LlsdNotation.TryRead("{id:i1", out _));
            Assert.False(LlsdNotation.TryRead("{id:i1}extra", out _));
            Assert.False(LlsdNotation.TryRead("{id:i1,id:i2}", out _));
            Assert.False(LlsdNotation.TryRead("[}", out _));
            Assert.False(LlsdNotation.TryRead(string.Empty, out _));
        }

        [Fact]
        public void GenericStreamingMessageReadsTheMaterialOverridePayload()
        {
            var notation = """{id:i42,te:[i0],od:[{bc:[r1,r0,r0,r1]}]}""";
            var body = StreamingBody(SimMessages.GenericStreamingGltfMaterialOverride, notation);
            Assert.True(SimMessages.TryReadGenericStreamingMessage(body, out var method, out var data));
            Assert.Equal(SimMessages.GenericStreamingGltfMaterialOverride, method);
            Assert.Equal(notation, Encoding.UTF8.GetString(data));
            Assert.False(SimMessages.TryReadGenericStreamingMessage(body[..^3], out _, out _));
            Assert.False(SimMessages.TryReadGenericStreamingMessage([0, 0, 0], out _, out _));
            Assert.False(SimMessages.TryReadGenericStreamingMessage(StreamingBody(0x1234, "x"), out var other, out _) == false);
            Assert.Equal(0x1234, other);
        }

        [Fact]
        public async Task MaterialOverrideStreamPublishesTypedFaces()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<ObjectMaterialOverrideEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var texture = Guid.Parse("eeee1111-2222-3333-4444-555555555555");
                var notation = $$"""{id:i9,te:[i0,i3],od:[{bc:[r1,r0.5,r0.25,r1],mf:r0.75,rf:r0.5,tex:[u"{{texture:D}}"],am:i2,ac:r0.4,ds:true,ti:[{o:[r0.1,r0.2],s:[r2,r3],r:r1.5},!]},{ec:[r0,r1,r0,r1]}]}""";
                grid.Simulator.Send(MessageId.GenericStreamingMessage, 105, StreamingBody(SimMessages.GenericStreamingGltfMaterialOverride, notation), PacketFlags.None);
                var update = await ExpectEventAsync<ObjectMaterialOverrideEvent>(reader, item => item.LocalId == 9);
                Assert.Equal(2, update.Faces.Count);
                Assert.Equal(0, update.Faces[0].Face);
                Assert.Equal(texture, Assert.Single(update.Faces[0].Textures));
                Assert.Equal(new[] { 1d, 0.5, 0.25, 1 }, update.Faces[0].BaseColor);
                Assert.Equal(0.75, update.Faces[0].MetallicFactor);
                Assert.Equal(2, update.Faces[0].AlphaMode);
                Assert.Equal(0.4, update.Faces[0].AlphaCutoff);
                Assert.True(update.Faces[0].DoubleSided);
                Assert.Equal(2, update.Faces[0].TextureTransforms.Count);
                Assert.Equal(new[] { 0.1, 0.2 }, update.Faces[0].TextureTransforms[0].Offset);
                Assert.Equal(new[] { 2d, 3 }, update.Faces[0].TextureTransforms[0].Scale);
                Assert.Equal(1.5, update.Faces[0].TextureTransforms[0].Rotation);
                Assert.Empty(update.Faces[0].TextureTransforms[1].Offset);
                Assert.Null(update.Faces[0].TextureTransforms[1].Rotation);
                Assert.Equal(3, update.Faces[1].Face);
                Assert.Null(update.Faces[1].MetallicFactor);
                Assert.Null(update.Faces[1].AlphaMode);
                Assert.Null(update.Faces[1].DoubleSided);

                // An unknown streaming method and a malformed notation payload are ignored.
                grid.Simulator.Send(MessageId.GenericStreamingMessage, 106, StreamingBody(0x1234, notation), PacketFlags.None);
                grid.Simulator.Send(MessageId.GenericStreamingMessage, 107, StreamingBody(SimMessages.GenericStreamingGltfMaterialOverride, "{id:i9"), PacketFlags.None);
                grid.Simulator.Send(MessageId.StartPingCheck, 108, [1, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MaterialOverrideStateReplacesEveryFaceAndIsRegionScoped()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var objects = client.Subscribe<ObjectChangedEvent>();
                using var events = client.Subscribe<ObjectMaterialOverrideEvent>();
                await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var eventReader = events.ReadAllAsync(token).GetAsyncEnumerator(token);

                grid.Simulator.Send(MessageId.ObjectUpdate, 120, ObjectFull(9, s_objectId, new Vector3(1, 2, 3), ObjectFlags.None), PacketFlags.Reliable);
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, item => item.Object.LocalId == 9);

                var first = $$"""{id:i9,te:[i0,i1],od:[{mf:r0.2},{rf:r0.8}]}""";
                grid.Simulator.Send(MessageId.GenericStreamingMessage, 121, StreamingBody(SimMessages.GenericStreamingGltfMaterialOverride, first), PacketFlags.None);
                var update = await ExpectEventAsync<ObjectMaterialOverrideEvent>(eventReader, item => item.LocalId == 9);
                Assert.Equal(s_objectId, update.ObjectId);
                Assert.Equal(GridFixture.RegionHandle, update.RegionHandle);
                Assert.Equal(new[] { 0, 1 }, update.Faces.Select(face => face.Face));
                var cached = client.Objects.GetMaterialOverride(s_objectId);
                Assert.NotNull(cached);
                Assert.Equal(2, cached.Faces.Count);
                // Unchanged overrides return the same instance so the renderer can skip re-decoding faces.
                Assert.Same(cached, client.Objects.GetMaterialOverride(GridFixture.RegionHandle, 9));

                // The viewer replaces the whole override list: faces absent from "te" are reset.
                var replacement = $$"""{id:i9,te:[i3],od:[{ec:[r0,r0.5,r1,r1]}]}""";
                grid.Simulator.Send(MessageId.GenericStreamingMessage, 122, StreamingBody(SimMessages.GenericStreamingGltfMaterialOverride, replacement), PacketFlags.None);
                update = await ExpectEventAsync<ObjectMaterialOverrideEvent>(eventReader, item => item.LocalId == 9);
                Assert.Equal(3, Assert.Single(update.Faces).Face);
                cached = client.Objects.GetMaterialOverride(GridFixture.RegionHandle, 9);
                Assert.NotNull(cached);
                Assert.Equal(3, Assert.Single(cached.Faces).Face);

                // An empty "te" array is the viewer's full clear and removes the cached entry.
                grid.Simulator.Send(MessageId.GenericStreamingMessage, 123, StreamingBody(SimMessages.GenericStreamingGltfMaterialOverride, """{id:i9,te:[],od:[]}"""), PacketFlags.None);
                update = await ExpectEventAsync<ObjectMaterialOverrideEvent>(eventReader, item => item.LocalId == 9);
                Assert.Empty(update.Faces);
                Assert.Null(client.Objects.GetMaterialOverride(s_objectId));

                // A child region's override is keyed by its own handle and resolves its own object id.
                grid.Simulator.Send(MessageId.EnableSimulator, 124, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                var neighborObject = Guid.Parse("12345678-1234-5678-1234-123456789abd");
                grid.Neighbor.Send(MessageId.ObjectUpdate, 125, ObjectFull(9, neighborObject, new Vector3(4, 5, 6), ObjectFlags.None, regionHandle: NeighborHandle), PacketFlags.Reliable);
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, item => item.Object.Id == neighborObject);
                grid.Neighbor.Send(MessageId.GenericStreamingMessage, 126, StreamingBody(SimMessages.GenericStreamingGltfMaterialOverride, """{id:i9,te:[i2],od:[{am:i1}]}"""), PacketFlags.None);
                update = await ExpectEventAsync<ObjectMaterialOverrideEvent>(eventReader, item => item.RegionHandle == NeighborHandle);
                Assert.Equal(neighborObject, update.ObjectId);
                Assert.Equal(2, Assert.Single(update.Faces).Face);
                Assert.Equal(1, Assert.Single(update.Faces).AlphaMode);
                Assert.Equal(neighborObject, client.Objects.GetMaterialOverride(update.RegionHandle, 9)?.ObjectId);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MaterialOverrideUpdatesPostTheViewerArray()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            string? captured = null;
            grid.ObjectMediaHandler = async (request, ct) =>
            {
                Assert.Equal("/modify-material", request.RequestUri!.AbsolutePath);
                captured = await request.Content!.ReadAsStringAsync(ct);
                return GridFixture.Ok("");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Objects.SetMaterialOverrideAsync(s_objectId, 4, """{"baseColorFactor":[1,0,0,1]}""", token);
                var body = XElement.Parse(captured!);
                var entries = body.Descendants("map").First();
                Assert.Contains(s_objectId.ToString("D"), entries.Value);
                Assert.Contains("baseColorFactor", entries.Value);
                Assert.Equal("4", body.Descendants("integer").Last().Value);

                await client.Objects.ClearMaterialOverrideAsync(s_objectId, 4, token);
                var cleared = XElement.Parse(captured!);
                var clearedJson = cleared.Descendants("key").First(element => element.Value == "gltf_json").ElementsAfterSelf().First();
                Assert.Equal(string.Empty, clearedJson.Value);

                await client.Objects.SetMaterialOverrideAsync(s_objectId, 0, "{}", token);
                await Assert.ThrowsAsync<ObjectMaterialException>(() => client.Objects.SetMaterialOverrideAsync(s_objectId, 0, "{not json", token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] StreamingBody(ushort method, string notation)
        {
            var text = Encoding.UTF8.GetBytes(notation);
            var body = new byte[4 + text.Length + 1];
            BinaryPrimitives.WriteUInt16LittleEndian(body, method);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), checked((ushort)(text.Length + 1)));
            text.CopyTo(body.AsSpan(4));
            return body;
        }
    }
}

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData("eeee1111-2222-3333-4444-666666666666")]
        // Takes the material off the face
        [InlineData("00000000-0000-0000-0000-000000000000")]
        public async Task ModifyMaterialParamsBatchesAssetIdsAndRejectsSuccessFalse(string secondAsset)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var material = new Guid("eeee1111-2222-3333-4444-555555555555");
            var second = new Guid(secondAsset);
            var requests = 0;
            grid.ObjectMediaHandler = async (request, ct) =>
            {
                Assert.Equal("/modify-material", request.RequestUri!.AbsolutePath);
                Assert.Equal(HttpMethod.Post, request.Method);
                var body = Assert.IsType<LlsdXml.Array>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                Assert.Equal(2, body.Items.Count);
                var first = Assert.IsType<LlsdXml.Map>(body.Items[0]);
                var secondRow = Assert.IsType<LlsdXml.Map>(body.Items[1]);
                Assert.Equal(s_objectId, Assert.IsType<LlsdXml.Scalar<Guid>>(first.Entries["object_id"]).Data);
                Assert.Equal(0, Assert.IsType<LlsdXml.Scalar<int>>(first.Entries["side"]).Data);
                Assert.Equal(material, Assert.IsType<LlsdXml.Scalar<Guid>>(first.Entries["asset_id"]).Data);
                Assert.Equal("{}", Assert.IsType<LlsdXml.Scalar<string>>(first.Entries["gltf_json"]).Data);
                Assert.Equal(1, Assert.IsType<LlsdXml.Scalar<int>>(secondRow.Entries["side"]).Data);
                Assert.Equal(second, Assert.IsType<LlsdXml.Scalar<Guid>>(secondRow.Entries["asset_id"]).Data);
                Interlocked.Increment(ref requests);
                return GridFixture.Ok("<llsd><map><key>success</key><boolean>true</boolean></map></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Objects.ApplyMaterialAssetsAsync(
                [
                    new ObjectMaterialAssetUpdate(s_objectId, 0, material, "{}"),
                    new ObjectMaterialAssetUpdate(s_objectId, 1, second),
                ], token);
                Assert.Equal(1, requests);

                grid.ObjectMediaHandler = (_, _) => Task.FromResult(GridFixture.Ok("<llsd><map><key>success</key><boolean>false</boolean><key>message</key><string>denied</string></map></llsd>"));
                var error = await Assert.ThrowsAsync<ObjectMaterialException>(() =>
                    client.Objects.SetMaterialOverrideAsync(s_objectId, 0, "{}", token));
                Assert.Equal("ModifyMaterialParamsRejected", error.Code);
                Assert.Equal("denied", error.Detail);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
