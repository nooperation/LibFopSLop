using System.Text;
using System.Xml.Linq;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class ScriptUploadTests
    {
        [Theory]
        [InlineData(true, false)]
        [InlineData(false, false)]
        [InlineData(true, true)]
        [InlineData(false, true)]
        public async Task ScriptUploadUsesExactSourceAndReturnsCompilerOutcome(bool compiled, bool personal)
        {
            var token = TestContext.Current.CancellationToken;
            var calls = 0;
            var source = Encoding.UTF8.GetBytes("default { state_entry() { string text = \"Hello & goodbye\"; } }");
            var capability = personal == true ? "UpdateScriptAgent" : "UpdateScriptTask";
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { [capability] = new("https://example.invalid/script-update") });
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                calls++;
                Assert.Equal(HttpMethod.Post, request.Method);
                if (request.RequestUri!.AbsolutePath == "/script-update")
                {
                    Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType!.MediaType);
                    var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content.ReadAsStringAsync(ct))));
                    Assert.Equal(GridFixture.Session, Assert.IsType<LlsdXml.Scalar<Guid>>(body.Entries["item_id"]).Data);
                    Assert.Equal("mono", Assert.IsType<LlsdXml.Scalar<string>>(body.Entries["target"]).Data);
                    if (personal == true)
                    {
                        Assert.Equal(2, body.Entries.Count);
                    }
                    else
                    {
                        Assert.Equal(GridFixture.Agent, Assert.IsType<LlsdXml.Scalar<Guid>>(body.Entries["task_id"]).Data);
                        Assert.False(Assert.IsType<LlsdXml.Scalar<bool>>(body.Entries["is_script_running"]).Data);
                        Assert.Equal(Guid.Empty, Assert.IsType<LlsdXml.Scalar<Guid>>(body.Entries["experience"]).Data);
                    }
                    return GridFixture.Ok("<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/script-uploader</uri></map></llsd>");
                }

                Assert.Equal("/script-uploader", request.RequestUri.AbsolutePath);
                // The viewer posts uploader bodies through LLCore defaults, so the uploader receives llsd+xml.
                Assert.Equal(LlsdXml.MediaType, request.Content!.Headers.ContentType!.MediaType);
                Assert.Equal(source, await request.Content.ReadAsByteArrayAsync(ct));
                var flag = compiled == true ? "true" : "false";
                var errors = compiled == true ? "" : "<string>Syntax error</string>";
                return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>compiled</key><boolean>{flag}</boolean><key>new_asset</key><uuid>{GridFixture.Agent:D}</uuid><key>errors</key><array>{errors}</array></map></llsd>");
            }));

            (Guid AssetId, bool Compiled, int ErrorCount) result;
            if (personal == true)
            {
                var uploaded = await http.UploadPersonalScriptAsync(grants, GridFixture.Session, source, token);
                result = (uploaded.AssetId, uploaded.Compiled, uploaded.Errors.Count);
            }
            else
            {
                var uploaded = await http.UploadTaskScriptAsync(grants, GridFixture.Agent, GridFixture.Session, false, source, token);
                result = (uploaded.AssetId, uploaded.Compiled, uploaded.Errors.Count);
            }
            Assert.Equal(2, calls);
            Assert.Equal(compiled, result.Compiled);
            Assert.Equal(GridFixture.Agent, result.AssetId);
            Assert.Equal(compiled == true ? 0 : 1, result.ErrorCount);
        }

        [Fact]
        public async Task ScriptUploadSendsTheSelectedCompileTargetAndExperience()
        {
            var token = TestContext.Current.CancellationToken;
            var experience = new Guid("aaaa0000-0000-0000-0000-000000000001");
            var grants = new RegionCapabilities(new Dictionary<string, Uri>
            {
                ["UpdateScriptTask"] = new("https://example.invalid/script-update"),
                ["UpdateScriptAgent"] = new("https://example.invalid/script-update"),
            });
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                if (request.RequestUri!.AbsolutePath == "/script-update")
                {
                    var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                    if (body.Entries.ContainsKey("task_id") == true)
                    {
                        Assert.Equal("lsl-luau", Assert.IsType<LlsdXml.Scalar<string>>(body.Entries["target"]).Data);
                        Assert.Equal(experience, Assert.IsType<LlsdXml.Scalar<Guid>>(body.Entries["experience"]).Data);
                        Assert.True(Assert.IsType<LlsdXml.Scalar<bool>>(body.Entries["is_script_running"]).Data);
                    }
                    else
                    {
                        Assert.Equal("luau", Assert.IsType<LlsdXml.Scalar<string>>(body.Entries["target"]).Data);
                    }

                    return GridFixture.Ok("<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/script-uploader</uri></map></llsd>");
                }

                return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>compiled</key><boolean>true</boolean><key>new_asset</key><uuid>{GridFixture.Agent:D}</uuid></map></llsd>");
            }));

            _ = await http.UploadTaskScriptAsync(grants, GridFixture.Agent, GridFixture.Session, true, "lsl-luau", experience, "x"u8.ToArray(), token);
            _ = await http.UploadPersonalScriptAsync(grants, GridFixture.Session, "luau", "x"u8.ToArray(), token);
        }

        [Fact]
        public async Task ScriptUploadRetriesAFailedStageTwoWithAFreshUploader()
        {
            var token = TestContext.Current.CancellationToken;
            var offers = 0;
            var uploads = 0;
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["UpdateScriptAgent"] = new("https://example.invalid/script-update") });
            using var http = new GridHttp(new StubHttpHandler((request, _) =>
            {
                if (request.RequestUri!.AbsolutePath == "/script-update")
                {
                    offers++;
                    return Task.FromResult(GridFixture.Ok("<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/script-uploader</uri></map></llsd>"));
                }

                uploads++;
                if (uploads < 3)
                {
                    return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError));
                }

                return Task.FromResult(GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>compiled</key><boolean>true</boolean><key>new_asset</key><uuid>{GridFixture.Agent:D}</uuid></map></llsd>"));
            }))
            {
                DelayAsync = (_, _) => Task.CompletedTask,
            };

            var result = await http.UploadPersonalScriptAsync(grants, GridFixture.Session, "x"u8.ToArray(), token);
            Assert.True(result.Compiled);
            Assert.Equal(3, offers);
            Assert.Equal(3, uploads);
        }

        [Fact]
        public async Task ScriptUploadTreatsAMissingCompiledFlagAsCompileFailure()
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["UpdateScriptAgent"] = new("https://example.invalid/script-update") });
            using var http = new GridHttp(new StubHttpHandler((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/script-update"
                ? GridFixture.Ok("<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/script-uploader</uri></map></llsd>")
                : GridFixture.Ok("<llsd><map><key>state</key><string>complete</string></map></llsd>"))));

            var result = await http.UploadPersonalScriptAsync(grants, GridFixture.Session, "x"u8.ToArray(), token);
            Assert.False(result.Compiled);
            Assert.Empty(result.Errors);
            Assert.Equal(Guid.Empty, result.AssetId);
        }

        [Fact]
        public async Task ScriptUploadGivesUpAfterThreeIncompleteStageTwoAnswers()
        {
            var token = TestContext.Current.CancellationToken;
            var uploads = 0;
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["UpdateScriptAgent"] = new("https://example.invalid/script-update") });
            using var http = new GridHttp(new StubHttpHandler((request, _) =>
            {
                if (request.RequestUri!.AbsolutePath == "/script-update")
                {
                    return Task.FromResult(GridFixture.Ok("<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/script-uploader</uri></map></llsd>"));
                }

                uploads++;
                return Task.FromResult(GridFixture.Ok("<llsd><map><key>state</key><string>pending</string></map></llsd>"));
            }))
            {
                DelayAsync = (_, _) => Task.CompletedTask,
            };

            var error = await Assert.ThrowsAsync<GridException>(() => http.UploadPersonalScriptAsync(grants, GridFixture.Session, "x"u8.ToArray(), token));
            Assert.Equal(GridErrorCode.InvalidCapabilityResponse, error.Code);
            Assert.Equal(3, uploads);
        }

        [Theory]
        [InlineData("http://example.invalid/uploader", 0, GridErrorCode.InvalidUploadEndpoint)]
        [InlineData("https://other.invalid/uploader", 0, GridErrorCode.InvalidUploadEndpoint)]
        [InlineData("https://example.invalid/uploader#fragment", 0, GridErrorCode.InvalidUploadEndpoint)]
        [InlineData("https://example.invalid/uploader", 1, GridErrorCode.UploadChargeNotAllowed)]
        public async Task TaskScriptUploadRejectsUnapprovedEndpointOrChargeBeforeSendingSource(string uploader, int charge, GridErrorCode expected)
        {
            var token = TestContext.Current.CancellationToken;
            var calls = 0;
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["UpdateScriptTask"] = new("https://example.invalid/script-update") });
            using var http = new GridHttp(new StubHttpHandler((request, _) =>
            {
                calls++;
                Assert.Equal("/script-update", request.RequestUri!.AbsolutePath);
                return Task.FromResult(GridFixture.Ok($"<llsd><map><key>state</key><string>upload</string><key>uploader</key><string>{uploader}</string><key>upload_price</key><integer>{charge}</integer></map></llsd>"));
            }));
            var error = await Assert.ThrowsAsync<GridException>(() => http.UploadTaskScriptAsync(grants, GridFixture.Agent, GridFixture.Session, false, new byte[] { 1, 2, 3 }, token));
            Assert.Equal(expected, error.Code);
            Assert.Equal(1, calls);
            Assert.DoesNotContain("example.invalid", error.ToString());
        }
    }
}
