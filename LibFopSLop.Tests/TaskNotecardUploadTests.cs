using System.Net;
using System.Text;
using System.Xml.Linq;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class TaskNotecardUploadTests
    {
        [Fact]
        public async Task TaskNotecardUploadUsesTheViewerMetadataAndReturnsTheAssetId()
        {
            var token = TestContext.Current.CancellationToken;
            var objectId = new Guid("aaaa1111-2222-3333-4444-555566667777");
            var itemId = new Guid("bbbb1111-2222-3333-4444-555566667777");
            var assetId = new Guid("cccc1111-2222-3333-4444-555566667777");
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["UpdateNotecardTaskInventory"] = new("https://example.invalid/task-note") });
            var calls = 0;
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                calls++;
                Assert.Equal(HttpMethod.Post, request.Method);
                if (request.RequestUri!.AbsolutePath == "/task-note")
                {
                    var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                    Assert.Equal(2, body.Entries.Count);
                    Assert.Equal(objectId, Assert.IsType<LlsdXml.Scalar<Guid>>(body.Entries["task_id"]).Data);
                    Assert.Equal(itemId, Assert.IsType<LlsdXml.Scalar<Guid>>(body.Entries["item_id"]).Data);
                    return GridFixture.Ok("<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/task-note-upload</uri></map></llsd>");
                }

                Assert.Equal("/task-note-upload", request.RequestUri.AbsolutePath);
                // The viewer posts uploader bodies through LLCore defaults, so the uploader receives llsd+xml.
                Assert.Equal(LlsdXml.MediaType, request.Content!.Headers.ContentType!.MediaType);
                Assert.Equal("note text"u8.ToArray(), await request.Content.ReadAsByteArrayAsync(ct));
                return GridFixture.Ok("<llsd><map><key>state</key><string>complete</string><key>new_asset</key><uuid>" +
                    assetId.ToString("D") + "</uuid></map></llsd>");
            }));

            var uploaded = await http.UploadTaskNotecardAsync(grants, objectId, itemId, "note text"u8.ToArray(), token);
            Assert.Equal(assetId, uploaded);
            Assert.Equal(2, calls);
        }

        [Fact]
        public async Task TaskNotecardUploadSurfacesTheServerMessageAndLabelFromStageOne()
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["UpdateNotecardTaskInventory"] = new("https://example.invalid/task-note") });
            using var http = new GridHttp(new StubHttpHandler((request, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(
                    "<llsd><map><key>message</key><string>Notecard is too big</string><key>label</key><string>ErrorMessage</string></map></llsd>",
                    Encoding.UTF8, LlsdXml.MediaType),
            })));

            var error = await Assert.ThrowsAsync<GridException>(() => http.UploadTaskNotecardAsync(
                grants, Guid.NewGuid(), Guid.NewGuid(), "note"u8.ToArray(), token));
            Assert.Equal(GridErrorCode.InvalidCapabilityResponse, error.Code);
            Assert.Equal(400, error.HttpStatus);
            Assert.Equal("Notecard is too big", error.ServerMessage);
            Assert.Equal("ErrorMessage", error.ServerLabel);
        }

        [Fact]
        public async Task TaskNotecardUploadRetriesThenSurfacesTheStageTwoMessage()
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["UpdateNotecardTaskInventory"] = new("https://example.invalid/task-note") });
            var uploads = 0;
            using var http = new GridHttp(new StubHttpHandler((request, _) =>
            {
                if (request.RequestUri!.AbsolutePath == "/task-note")
                {
                    return Task.FromResult(GridFixture.Ok(
                        "<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/task-note-upload</uri></map></llsd>"));
                }

                Interlocked.Increment(ref uploads);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                {
                    Content = new StringContent(
                        "<llsd><map><key>message</key><string>Upload service unavailable</string><key>label</key><string>UploadFailed</string></map></llsd>",
                        Encoding.UTF8, LlsdXml.MediaType),
                });
            }))
            {
                DelayAsync = (_, _) => Task.CompletedTask,
            };

            var error = await Assert.ThrowsAsync<GridException>(() => http.UploadTaskNotecardAsync(
                grants, Guid.NewGuid(), Guid.NewGuid(), "note"u8.ToArray(), token));
            Assert.Equal(3, uploads);
            Assert.Equal(503, error.HttpStatus);
            Assert.Equal("Upload service unavailable", error.ServerMessage);
            Assert.Equal("UploadFailed", error.ServerLabel);
        }
    }
}