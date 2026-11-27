using System.Buffers.Binary;
using System.Text;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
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
                var notation = $$"""{id:i9,te:[i0,i3],od:[{bc:[r1,r0.5,r0.25,r1],mf:r0.75,rf:r0.5,tex:[u"{{texture:D}}"]},{ec:[r0,r1,r0,r1]}]}""";
                grid.Simulator.Send(MessageId.GenericStreamingMessage, 105,
                    StreamingBody(SimMessages.GenericStreamingGltfMaterialOverride, notation), PacketFlags.None);
                var update = await ExpectEventAsync<ObjectMaterialOverrideEvent>(reader, item => item.LocalId == 9);
                Assert.Equal(2, update.Faces.Count);
                Assert.Equal(0, update.Faces[0].Face);
                Assert.Equal(texture, Assert.Single(update.Faces[0].Textures));
                Assert.Equal(new[] { 1d, 0.5, 0.25, 1 }, update.Faces[0].BaseColor);
                Assert.Equal(0.75, update.Faces[0].MetallicFactor);
                Assert.Equal(3, update.Faces[1].Face);
                Assert.Null(update.Faces[1].MetallicFactor);

                // An unknown streaming method and a malformed notation payload are ignored.
                grid.Simulator.Send(MessageId.GenericStreamingMessage, 106, StreamingBody(0x1234, notation), PacketFlags.None);
                grid.Simulator.Send(MessageId.GenericStreamingMessage, 107,
                    StreamingBody(SimMessages.GenericStreamingGltfMaterialOverride, "{id:i9"), PacketFlags.None);
                grid.Simulator.Send(MessageId.StartPingCheck, 108, [1, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
            }
            finally
            {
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
