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
        private static readonly Guid s_legacyNormalMap = new("11111111-2222-3333-4444-555555555555");
        private static readonly Guid s_legacySpecularMap = new("66666666-7777-8888-9999-aaaaaaaaaaaa");

        [Fact]
        public async Task LegacyMaterialsRequestedDuringARegionCrossingWaitForTheNewCapabilities()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var materialId = new Guid("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
            grid.RenderMaterialsHandler = (_, _) => Task.FromResult(GridFixture.Ok(MaterialsResponse(materialId, MaterialMap())));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var transitions = client.Subscribe<RegionTransitionStartedEvent>();
                using var entered = client.Subscribe<RegionEnteredEvent>();
                await using var transitionReader = transitions.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var enteredReader = entered.ReadAllAsync(token).GetAsyncEnumerator(token);

                grid.Simulator.Send(MessageId.CrossedRegion, 105, CrossedRegionBody(GridFixture.Seed.AbsoluteUri, NeighborHandle, new Vector3(10, 20, 30)), PacketFlags.Reliable);
                await ExpectEventAsync<RegionTransitionStartedEvent>(transitionReader, item => item.Kind == "CrossedRegion");
                // The event comes just before the old region ends; the first packet to the new one comes after
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);

                // The old region's capabilities are gone and the new region's start at its AgentMovementComplete. The
                // objects the new simulator sends in between ask for their materials now: the request waits, as
                // LLMaterialMgr leaves a region's queue alone until capabilitiesReceived (llmaterialmgr.cpp:631).
                var pending = client.Objects.GetLegacyMaterialsAsync([materialId], token);
                await Task.Delay(150, token);
                Assert.False(pending.IsCompleted, pending.Exception?.ToString());

                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                var reply = await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                grid.Neighbor.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent, NeighborHandle));
                grid.Neighbor.Ack(103, reply.Sequence);
                await ExpectEventAsync<RegionEnteredEvent>(enteredReader, item => item.RegionHandle == NeighborHandle);

                var materials = await pending.WaitAsync(token);
                AssertLegacyMaterial(Assert.Single(materials).Value);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MaterialsOfANeighboursObjectsAreReadAndWrittenInTheirOwnRegion()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var materialId = new Guid("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
            var asked = new List<HttpMethod>();
            grid.RenderMaterialsHandler = (_, _) => throw new InvalidOperationException("The agent's region does not hold the object.");
            grid.NeighborRenderMaterialsHandler = (request, _) =>
            {
                asked.Add(request.Method);
                return Task.FromResult(GridFixture.Ok(request.Method == HttpMethod.Put ? "<llsd><map/></llsd>" : MaterialsResponse(materialId, MaterialMap())));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                var early = await Assert.ThrowsAsync<GridException>(() => client.Objects.GetLegacyMaterialsForRegionAsync(NeighborHandle, [materialId], token));
                Assert.Equal(GridErrorCode.CapabilityNotGranted, early.Code);

                var rootPoll = await grid.Polls.Reader.ReadAsync(token);
                rootPoll.Batch.SetResult(Batch(2, $$"""
                    <map><key>message</key><string>EstablishAgentCommunication</string><key>body</key><map>
                    <key>agent-id</key><uuid>{{GridFixture.Agent:D}}</uuid>
                    <key>seed-capability</key><string>https://example.invalid/neighbor-seed</string>
                    <key>sim-ip-and-port</key><string>127.0.0.1:9100</string>
                    </map></map>
                    """));
                await grid.NeighborPolls.Reader.ReadAsync(token);

                // A region takes only so many requests a second, by the fixture's clock
                async Task<T> Paced<T>(Task<T> request)
                {
                    await PacedAsync(request);
                    return await request;
                }

                async Task PacedAsync(Task request)
                {
                    while (request.IsCompleted == false)
                    {
                        grid.Clock.Advance(TimeSpan.FromMilliseconds(500));
                        await Task.Delay(5, token);
                    }

                    await request;
                }

                AssertLegacyMaterial(Assert.Single(await Paced(client.Objects.GetAllLegacyMaterialsForRegionAsync(NeighborHandle, token))).Value);
                AssertLegacyMaterial(Assert.Single(await Paced(client.Objects.GetLegacyMaterialsForRegionAsync(NeighborHandle, [materialId], token))).Value);
                await PacedAsync(client.Objects.SetLegacyFaceMaterialsAsync([new LegacyFaceMaterialUpdate(1234, 2, LegacyMaterial.Default, NeighborHandle)], token));
                Assert.Equal([HttpMethod.Get, HttpMethod.Post, HttpMethod.Put], asked);
                await Assert.ThrowsAsync<ArgumentException>(() => client.Objects.SetLegacyFaceMaterialsAsync(
                    [new LegacyFaceMaterialUpdate(1, 0, null), new LegacyFaceMaterialUpdate(1, 0, null, NeighborHandle)], token));
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task RenderMaterialsGetsAllAndByMaterialId()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var materialId = new Guid("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
            var gets = 0;
            grid.RenderMaterialsHandler = async (request, ct) =>
            {
                if (request.Method == HttpMethod.Get)
                {
                    gets++;
                    return GridFixture.Ok(MaterialsResponse(materialId, MaterialMap()));
                }

                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType?.MediaType);
                var requestBody = XElement.Parse(await request.Content.ReadAsStringAsync(ct));
                var ids = Assert.IsType<LlsdXml.Array>(ReadZipped(requestBody));
                var idBytes = Assert.IsType<LlsdXml.Scalar<ReadOnlyMemory<byte>>>(Assert.Single(ids.Items)).Data;
                Assert.Equal(MaterialBytes(materialId), idBytes.ToArray());
                return GridFixture.Ok(MaterialsResponse(materialId, MaterialMap()));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var all = await client.Objects.GetAllLegacyMaterialsAsync(token);
                Assert.Equal(1, gets);
                AssertLegacyMaterial(Assert.Single(all).Value);
                Assert.Equal(materialId, Assert.Single(all).Key);

                var byId = await client.Objects.GetLegacyMaterialsAsync([materialId], token);
                AssertLegacyMaterial(Assert.Single(byId).Value);

                await Assert.ThrowsAsync<ArgumentException>(() =>
                    client.Objects.GetLegacyMaterialsAsync([], token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Objects.GetLegacyMaterialsAsync([Guid.Empty], token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task RenderMaterialsPutsFaceMaterialsAndClearsWithNull()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            LlsdXml.Map? posted = null;
            grid.RenderMaterialsHandler = async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Put, request.Method);
                Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType?.MediaType);
                posted = Assert.IsType<LlsdXml.Map>(ReadZipped(XElement.Parse(await request.Content.ReadAsStringAsync(ct))));
                return GridFixture.Ok("<llsd><map/></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var update = LegacyMaterial.Default with { NormalOffsetX = 0.5f, SpecularRed = 10 };
                await client.Objects.SetLegacyFaceMaterialsAsync(
                [
                    new LegacyFaceMaterialUpdate(1234, 2, update),
                    new LegacyFaceMaterialUpdate(1234, 3, null),
                ], token);

                Assert.NotNull(posted);
                var rows = Assert.IsType<LlsdXml.Array>(Assert.Single(posted!.Entries).Value);
                Assert.Equal(2, rows.Items.Count);
                var first = Assert.IsType<LlsdXml.Map>(rows.Items[0]);
                Assert.Equal(2, Assert.IsType<LlsdXml.Scalar<int>>(first.Entries["Face"]).Data);
                Assert.Equal(1234, Assert.IsType<LlsdXml.Scalar<int>>(first.Entries["ID"]).Data);
                var material = Assert.IsType<LlsdXml.Map>(first.Entries["Material"]);
                Assert.Equal(5000, Assert.IsType<LlsdXml.Scalar<int>>(material.Entries["NormOffsetX"]).Data);
                var color = Assert.IsType<LlsdXml.Array>(material.Entries["SpecColor"]);
                Assert.Equal(10, Assert.IsType<LlsdXml.Scalar<int>>(color.Items[0]).Data);
                Assert.Equal(255, Assert.IsType<LlsdXml.Scalar<int>>(color.Items[1]).Data);
                var second = Assert.IsType<LlsdXml.Map>(rows.Items[1]);
                Assert.False(second.Entries.ContainsKey("Material"));

                await Assert.ThrowsAsync<ArgumentException>(() =>
                    client.Objects.SetLegacyFaceMaterialsAsync([], token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Objects.SetLegacyFaceMaterialsAsync([new LegacyFaceMaterialUpdate(0, 0, LegacyMaterial.Default)], token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Objects.SetLegacyFaceMaterialsAsync([new LegacyFaceMaterialUpdate(1, 300, LegacyMaterial.Default)], token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task RenderMaterialsWithoutTheCapabilityReportsCapabilityNotGranted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<GridException>(() =>
                    client.Objects.GetAllLegacyMaterialsAsync(token));
                Assert.Equal(GridErrorCode.CapabilityNotGranted, error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static void AssertLegacyMaterial(LegacyMaterial material)
        {
            Assert.Equal(s_legacyNormalMap, material.NormalMap);
            Assert.Equal(0.5f, material.NormalOffsetX);
            Assert.Equal(1f, material.NormalRepeatX);
            Assert.Equal(s_legacySpecularMap, material.SpecularMap);
            Assert.Equal(
                (10, 20, 30, 40, 51, 2, 1, 5),
                (material.SpecularRed, material.SpecularGreen, material.SpecularBlue, material.SpecularAlpha,
                    material.SpecularExponent, material.EnvironmentIntensity, material.DiffuseAlphaMode,
                    material.AlphaMaskCutoff));
        }

        private static LlsdXml.Map MaterialMap()
        {
            return new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["NormMap"] = new LlsdXml.Scalar<Guid>(s_legacyNormalMap),
                ["NormOffsetX"] = new LlsdXml.Scalar<int>(5000),
                ["NormOffsetY"] = new LlsdXml.Scalar<int>(0),
                ["NormRepeatX"] = new LlsdXml.Scalar<int>(10000),
                ["NormRepeatY"] = new LlsdXml.Scalar<int>(10000),
                ["NormRotation"] = new LlsdXml.Scalar<int>(0),
                ["SpecMap"] = new LlsdXml.Scalar<Guid>(s_legacySpecularMap),
                ["SpecOffsetX"] = new LlsdXml.Scalar<int>(0),
                ["SpecOffsetY"] = new LlsdXml.Scalar<int>(0),
                ["SpecRepeatX"] = new LlsdXml.Scalar<int>(10000),
                ["SpecRepeatY"] = new LlsdXml.Scalar<int>(10000),
                ["SpecRotation"] = new LlsdXml.Scalar<int>(0),
                ["SpecColor"] = new LlsdXml.Array([
                    new LlsdXml.Scalar<int>(10), new LlsdXml.Scalar<int>(20),
                    new LlsdXml.Scalar<int>(30), new LlsdXml.Scalar<int>(40),
                ]),
                ["SpecExp"] = new LlsdXml.Scalar<int>(51),
                ["EnvIntensity"] = new LlsdXml.Scalar<int>(2),
                ["DiffuseAlphaMode"] = new LlsdXml.Scalar<int>(1),
                ["AlphaMaskCutoff"] = new LlsdXml.Scalar<int>(5),
            });
        }

        private static string MaterialsResponse(Guid materialId, LlsdXml.Map material)
        {
            var row = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["ID"] = new LlsdXml.Scalar<ReadOnlyMemory<byte>>(MaterialBytes(materialId)),
                ["Material"] = material,
            });
            var zipped = LlsdZip.Pack(new LlsdXml.Array([row]));
            return LlsdXml.Write(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["Zipped"] = new LlsdXml.Scalar<ReadOnlyMemory<byte>>(zipped),
            }));
        }

        private static LlsdXml.Value ReadZipped(XElement document)
        {
            var binary = document.Element("map")!.Elements("key").Single(key => key.Value == "Zipped")
                .ElementsAfterSelf().First();
            return LlsdZip.Unpack(Convert.FromBase64String(binary.Value));
        }

        private static byte[] MaterialBytes(Guid id)
        {
            var bytes = new byte[16];
            id.TryWriteBytes(bytes, bigEndian: true, out _);
            return bytes;
        }
    }
}
