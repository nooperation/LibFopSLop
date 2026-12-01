using System.Xml.Linq;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class ExperienceAndAgentSettingTests
    {
        private static readonly Guid ExperienceId = new("aaaa1111-2222-3333-4444-555566667777");

        [Fact]
        public async Task ExperienceSearchAndInfoUseTheViewerQueriesAndParseRows()
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri>
            {
                ["FindExperienceByName"] = new("https://example.invalid/find"),
                ["GetExperienceInfo"] = new("https://example.invalid/info"),
            });
            using var http = new GridHttp(new StubHttpHandler((request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                var row = "<map><key>public_id</key><uuid>" + ExperienceId.ToString("D") + "</uuid>" +
                    "<key>name</key><string>Fixture Experience</string><key>description</key><string>about</string>" +
                    "<key>mature</key><boolean>1</boolean></map>";
                if (request.RequestUri!.AbsolutePath == "/find")
                {
                    Assert.Equal("?page=2&page_size=30&query=A%20B%20%26%20C", request.RequestUri.Query);
                    return Task.FromResult(GridFixture.Ok("<llsd><map><key>experience_keys</key><array>" + row + "</array></map></llsd>"));
                }

                Assert.Equal("/info/id/", request.RequestUri.AbsolutePath);
                var query = request.RequestUri.Query;
                return Task.FromResult(query == "?page_size=1&public_id=" + ExperienceId.ToString("D")
                    ? GridFixture.Ok("<llsd><map><key>experience_keys</key><array>" + row + "</array></map></llsd>")
                    : GridFixture.Ok("<llsd><map><key>experience_keys</key><array /></map></llsd>"));
            }));

            var rows = await http.FindExperiencesAsync(grants, " A B & C ", 2, token);
            var row = Assert.Single(rows);
            Assert.Equal(ExperienceId, row.PublicId);
            Assert.Equal("Fixture Experience", row.Name);
            Assert.Equal("about", row.Description);
            Assert.True(row.Mature);

            var info = await http.GetExperienceAsync(grants, ExperienceId, token);
            Assert.NotNull(info);
            Assert.Equal(ExperienceId, info.PublicId);
            Assert.Null(await http.GetExperienceAsync(grants, Guid.NewGuid(), token));
        }

        [Fact]
        public async Task AgentLanguageAndMaturityWritesUseTheViewerBodies()
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri>
            {
                ["UpdateAgentLanguage"] = new("https://example.invalid/language"),
                ["UpdateAgentInformation"] = new("https://example.invalid/info"),
            });
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                if (request.RequestUri!.AbsolutePath == "/language")
                {
                    Assert.Equal("de", Assert.IsType<LlsdXml.Scalar<string>>(body.Entries["language"]).Data);
                    Assert.False(Assert.IsType<LlsdXml.Scalar<bool>>(body.Entries["language_is_public"]).Data);
                    return GridFixture.Ok("<llsd><map /></llsd>");
                }

                var prefs = Assert.IsType<LlsdXml.Map>(body.Entries["access_prefs"]);
                Assert.Equal("A", Assert.IsType<LlsdXml.Scalar<string>>(prefs.Entries["max"]).Data);
                return GridFixture.Ok("<llsd><map><key>access_prefs</key><map><key>max</key><string>A</string></map></map></llsd>");
            }));

            await http.SetAgentLanguageAsync(grants, " de ", false, token);
            Assert.Equal(MaturityPreference.Adult, await http.SetMaturityPreferenceAsync(grants, MaturityPreference.Adult, token));
        }
    }
}
