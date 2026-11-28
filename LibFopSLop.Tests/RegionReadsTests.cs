using System.Numerics;
using System.Xml.Linq;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class RegionReadsTests
    {
        private static readonly Guid ParcelId = new("aaaa1111-2222-3333-4444-555566667777");

        [Fact]
        public async Task RemoteParcelRequestSendsLocationAndBinaryHandleAndReadsTheParcelId()
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["RemoteParcelRequest"] = new("https://example.invalid/parcel") });
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType!.MediaType);
                var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content.ReadAsStringAsync(ct))));
                var location = Assert.IsType<LlsdXml.Array>(body.Entries["location"]);
                Assert.Equal(3, location.Items.Count);
                Assert.Equal(12.5, Assert.IsType<LlsdXml.Scalar<double>>(location.Items[0]).Data);
                Assert.Equal(GridFixture.Agent, Assert.IsType<LlsdXml.Scalar<Guid>>(body.Entries["region_id"]).Data);
                var handle = Assert.IsType<LlsdXml.Scalar<ReadOnlyMemory<byte>>>(body.Entries["region_handle"]).Data.ToArray();
                Assert.Equal(8, handle.Length);
                Assert.Equal(0x000F_4000u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(handle.AsSpan(0, 4)));
                Assert.Equal($"<llsd><map><key>parcel_id</key><uuid>{ParcelId:D}</uuid></map></llsd>",
                    "<llsd><map><key>parcel_id</key><uuid>" + ParcelId.ToString("D") + "</uuid></map></llsd>");
                return GridFixture.Ok("<llsd><map><key>parcel_id</key><uuid>" + ParcelId.ToString("D") + "</uuid></map></llsd>");
            }));

            var parcelId = await http.GetParcelIdAsync(grants, GridFixture.Agent, new Vector3(12.5f, 1, 2), 0x000F_4000_0000_1000, token);
            Assert.Equal(ParcelId, parcelId);
        }

        [Fact]
        public async Task LandResourcesReadsTheScriptResourceUrlsAndFetchesTheDocument()
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["LandResources"] = new("https://example.invalid/land") });
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                if (request.RequestUri!.AbsolutePath == "/land")
                {
                    var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                    Assert.Equal(ParcelId, Assert.IsType<LlsdXml.Scalar<Guid>>(body.Entries["parcel_id"]).Data);
                    return GridFixture.Ok("<llsd><map><key>ScriptResourceSummary</key><string>https://example.invalid/summary</string>" +
                        "<key>ScriptResourceDetails</key><string>http://insecure.invalid/details</string></map></llsd>");
                }

                Assert.Equal("/summary", request.RequestUri.AbsolutePath);
                return GridFixture.Ok("<llsd><map><key>ScriptResourceSummary</key><map><key>used</key><integer>7</integer></map></map></llsd>");
            }));

            var documents = await http.GetLandResourcesAsync(grants, ParcelId, token);
            Assert.NotNull(documents.Summary);
            Assert.Null(documents.Details);
            var document = await http.GetAbsoluteDocumentAsync(documents.Summary!, LlsdXml.MediaType, token);
            var map = Assert.IsType<LlsdXml.Map>(document);
            Assert.True(map.Entries.ContainsKey("ScriptResourceSummary"));
        }

        [Fact]
        public async Task MeshUploadPermissionAndLslSyntaxParseTheirDocuments()
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri>
            {
                ["MeshUploadFlag"] = new("https://example.invalid/mesh"),
                ["LSLSyntax"] = new("https://example.invalid/syntax"),
            });
            using var http = new GridHttp(new StubHttpHandler((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
            {
                "/mesh" => GridFixture.Ok("<llsd><map><key>mesh_upload_status</key><string>valid</string></map></llsd>"),
                _ => GridFixture.Ok("<llsd><map><key>llsd-lsl-syntax-version</key><integer>2</integer><key>keywords</key><array /></map></llsd>"),
            })));

            var mesh = await http.GetMeshUploadPermissionAsync(grants, token);
            Assert.True(mesh.Allowed);
            Assert.Equal("valid", mesh.Status);

            var syntax = await http.GetLslSyntaxAsync(grants, token);
            Assert.Equal(2, syntax.Version);
            Assert.Equal(2, syntax.Document.Entries.Count);
        }
    }
}