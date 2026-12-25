using System.Numerics;
using System.Xml.Linq;
using LibFopSLop.Client.Models;
using LibFopSLop.Protocol;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        private const string ModelQuoteAnswer = """
            <llsd><map><key>state</key><string>upload</string><key>uploader</key><string>https://example.invalid/asset-upload-binary</string>
            <key>upload_price</key><integer>23</integer><key>data</key><map><key>resource_cost</key><real>1.5</real>
            <key>model_streaming_cost</key><real>0.25</real><key>physics_cost</key><real>0.5</real><key>simulation_cost</key><integer>1</integer></map></map></llsd>
            """;

        [Fact]
        public async Task AModelIsPricedWithoutItsTexturesAndUploadedWithThem()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot", benefits: TestBenefits());
            LlsdXml.Map? quoted = null;
            LlsdXml.Map? sent = null;
            grid.AssetUploadHandler = async (request, ct) =>
            {
                Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType?.MediaType);
                var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content.ReadAsStringAsync(ct))));
                if (request.RequestUri!.AbsolutePath == "/asset-upload")
                {
                    quoted = body;
                    return GridFixture.Ok(ModelQuoteAnswer);
                }

                sent = body;
                return GridFixture.Ok("<llsd><map><key>state</key><string>complete</string></map></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await SetObservedBalanceAsync(grid, client, 500, token);
                var quote = await client.Uploads.GetModelQuoteAsync(TestModel(), token);

                Assert.Equal((23, 1.5, 0.25, 0.5, 1.0), (quote.Price, quote.LandImpact, quote.DownloadWeight, quote.PhysicsWeight, quote.ServerWeight));
                Assert.NotNull(quoted);
                Assert.Equal("mesh", Assert.IsType<LlsdXml.Scalar<string>>(quoted.Entries["asset_type"]).Data);
                Assert.Equal("object", Assert.IsType<LlsdXml.Scalar<string>>(quoted.Entries["inventory_type"]).Data);
                var priced = Assert.IsType<LlsdXml.Map>(quoted.Entries["asset_resources"]);
                Assert.True(TextureBytes(priced).IsEmpty);
                var size = Assert.IsType<LlsdXml.Map>(Assert.Single(Assert.IsType<LlsdXml.Array>(priced.Entries["texture_info"]).Items));
                Assert.Equal(64, Assert.IsType<LlsdXml.Scalar<int>>(size.Entries["width"]).Data);
                Assert.Null(sent);

                await client.Uploads.UploadModelAsync(quote, token);
                Assert.NotNull(sent);
                Assert.Equal([1, 2, 3], TextureBytes(sent).ToArray());
                Assert.False(sent.Entries.ContainsKey("texture_info"));
                Assert.Equal(MeshBytes(priced).ToArray(), MeshBytes(sent).ToArray());
                var instance = Assert.IsType<LlsdXml.Map>(Assert.Single(Assert.IsType<LlsdXml.Array>(sent.Entries["instance_list"]).Items));
                Assert.Equal(2, Assert.IsType<LlsdXml.Scalar<int>>(instance.Entries["physics_shape_type"]).Data);
                var face = Assert.IsType<LlsdXml.Map>(Assert.Single(Assert.IsType<LlsdXml.Array>(instance.Entries["face_list"]).Items));
                Assert.Equal(0, Assert.IsType<LlsdXml.Scalar<int>>(face.Entries["image"]).Data);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }

            static ReadOnlyMemory<byte> TextureBytes(LlsdXml.Map resources) => Bytes(resources, "texture_list");
            static ReadOnlyMemory<byte> MeshBytes(LlsdXml.Map resources) => Bytes(resources, "mesh_list");
            static ReadOnlyMemory<byte> Bytes(LlsdXml.Map resources, string name) =>
                Assert.IsType<LlsdXml.Scalar<ReadOnlyMemory<byte>>>(Assert.Single(Assert.IsType<LlsdXml.Array>(resources.Entries[name]).Items)).Data;
        }

        [Fact]
        public async Task ARefusedModelSaysWhyAndAnUploadThatFailsIsNotRepeated()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot", benefits: TestBenefits());
            var refuse = true;
            var uploads = 0;
            grid.AssetUploadHandler = (request, _) =>
            {
                if (request.RequestUri!.AbsolutePath != "/asset-upload")
                {
                    uploads++;
                    return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.BadGateway));
                }

                return Task.FromResult(GridFixture.Ok(refuse
                    ? """
                      <llsd><map><key>state</key><string>error</string><key>error</key><map><key>message</key><string>Bad model.</string>
                      <key>identifier</key><string>MAV_BLOCK_MISSING</string><key>errors</key><array><map><key>message</key><string>No low level.</string></map></array></map></map></llsd>
                      """
                    : ModelQuoteAnswer));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var refusal = await Assert.ThrowsAsync<ModelUploadException>(() => client.Uploads.GetModelQuoteAsync(TestModel(), token));
                Assert.Equal(("ModelQuoteRefused", "MAV_BLOCK_MISSING", "Bad model. No low level."), (refusal.Code, refusal.Identifier, refusal.Detail));

                refuse = false;
                await SetObservedBalanceAsync(grid, client, 22, token);
                var quote = await client.Uploads.GetModelQuoteAsync(TestModel(), token);
                Assert.Equal("InsufficientFunds", (await Assert.ThrowsAsync<ModelUploadException>(() => client.Uploads.UploadModelAsync(quote, token))).Code);
                Assert.Equal(0, uploads);

                await SetObservedBalanceAsync(grid, client, 500, token, sequence: 1001);
                await Assert.ThrowsAnyAsync<Exception>(() => client.Uploads.UploadModelAsync(quote, token));
                Assert.Equal(1, uploads);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static ModelUpload TestModel()
        {
            var source = new ImportedModel("box", [ImportedMaterial.Default], [new ImportedMesh("box", ModelImportTests.Box(Vector3.Zero, 1))],
                [new ImportedInstance(0, "box", Matrix4x4.Identity)]);
            var built = ModelBuilder.Build(source, new ModelBuildOptions());
            var instances = built.Instances.Select(static instance => instance with { Faces = [new ModelFaceLook(Vector4.One, Texture: 0)] }).ToArray();
            return new ModelUpload("box", built.Meshes, instances, [new ModelTexture("skin", new byte[] { 1, 2, 3 }, 64, 64)]) { FolderId = Guid.NewGuid() };
        }
    }
}
