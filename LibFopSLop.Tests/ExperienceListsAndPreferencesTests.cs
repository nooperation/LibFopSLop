using System.Xml.Linq;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class ExperienceListsAndPreferencesTests
    {
        private static readonly Guid Allowed = new("aaaa1111-2222-3333-4444-555566667777");
        private static readonly Guid Blocked = new("bbbb1111-2222-3333-4444-555566667777");
        private static readonly Guid Other = new("cccc1111-2222-3333-4444-555566667777");

        [Fact]
        public async Task ExperienceListsAndPreferencesUseTheViewerQueries()
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri>
            {
                ["GetExperiences"] = new("https://example.invalid/allowed"),
                ["RegionExperiences"] = new("https://example.invalid/region"),
                ["GroupExperiences"] = new("https://example.invalid/group"),
                ["ExperiencePreferences"] = new("https://example.invalid/pref"),
                ["AgentExperiences"] = new("https://example.invalid/agent-experiences"),
                ["IsExperienceAdmin"] = new("https://example.invalid/admin"),
                ["IsExperienceContributor"] = new("https://example.invalid/admin"),
            });
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/allowed")
                {
                    Assert.Equal(HttpMethod.Get, request.Method);
                    return GridFixture.Ok("<llsd><map><key>experiences</key><array><uuid>" + Allowed.ToString("D") +
                        "</uuid></array><key>experience_ids</key><array /></map></llsd>");
                }

                if (path == "/region")
                {
                    Assert.Equal(string.Empty, request.RequestUri.Query);
                    if (request.Method == HttpMethod.Post)
                    {
                        var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                        Assert.Equal(Other, Assert.IsType<LlsdXml.Scalar<Guid>>(Assert.Single(Assert.IsType<LlsdXml.Array>(body.Entries["allowed"]).Items)).Data);
                        Assert.Equal(Blocked, Assert.IsType<LlsdXml.Scalar<Guid>>(Assert.Single(Assert.IsType<LlsdXml.Array>(body.Entries["blocked"]).Items)).Data);
                        Assert.Equal(Allowed, Assert.IsType<LlsdXml.Scalar<Guid>>(Assert.Single(Assert.IsType<LlsdXml.Array>(body.Entries["trusted"]).Items)).Data);
                    }
                    else
                    {
                        Assert.Equal(HttpMethod.Get, request.Method);
                    }

                    return GridFixture.Ok("<llsd><map><key>allowed</key><array><uuid>" + Other.ToString("D") +
                        "</uuid></array><key>blocked</key><array><uuid>" + Blocked.ToString("D") +
                        "</uuid></array><key>trusted</key><array><uuid>" + Allowed.ToString("D") +
                        "</uuid></array><key>default</key><uuid>" + Other.ToString("D") + "</uuid></map></llsd>");
                }

                if (path == "/group")
                {
                    Assert.Equal(HttpMethod.Get, request.Method);
                    Assert.Equal("?" + Allowed.ToString("D"), request.RequestUri.Query);
                    return GridFixture.Ok("<llsd><map><key>experience_ids</key><array><uuid>" + Other.ToString("D") +
                        "</uuid></array></map></llsd>");
                }

                if (path == "/agent-experiences")
                {
                    Assert.Equal(HttpMethod.Post, request.Method);
                    Assert.Equal("undef", XDocument.Parse(await request.Content!.ReadAsStringAsync(ct)).Root?.Element("undef")?.Name.LocalName);
                    return GridFixture.Ok("<llsd><map><key>experience_ids</key><array><uuid>" + Other.ToString("D") +
                        "</uuid></array><key>purchase</key><string>true</string></map></llsd>");
                }

                if (path == "/pref")
                {
                    if (request.Method == HttpMethod.Put)
                    {
                        var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                        var entry = Assert.IsType<LlsdXml.Map>(body.Entries[Other.ToString("D")]);
                        Assert.Equal("Allow", Assert.IsType<LlsdXml.Scalar<string>>(entry.Entries["permission"]).Data);
                        return GridFixture.Ok("<llsd><map><key>experiences</key><array><uuid>" + Other.ToString("D") + "</uuid></array></map></llsd>");
                    }

                    if (request.Method == HttpMethod.Delete)
                    {
                        Assert.Equal("?" + Other.ToString("D"), request.RequestUri.Query);
                        return GridFixture.Ok("<llsd><map><key>blocked</key><array><uuid>" + Other.ToString("D") + "</uuid></array></map></llsd>");
                    }

                    return GridFixture.Ok(request.RequestUri.Query switch
                    {
                        var query when query == "?" + Allowed.ToString("D") =>
                            "<llsd><map><key>experiences</key><array><uuid>" + Allowed.ToString("D") + "</uuid></array></map></llsd>",
                        var query when query == "?" + Blocked.ToString("D") =>
                            "<llsd><map><key>blocked</key><array><uuid>" + Blocked.ToString("D") + "</uuid></array></map></llsd>",
                        _ => "<llsd><map /></llsd>",
                    });
                }

                Assert.Equal("?experience_id=" + Allowed.ToString("D"), request.RequestUri.Query);
                return GridFixture.Ok("<llsd><map><key>status</key><boolean>1</boolean></map></llsd>");
            }));

            var lists = await http.GetAllowedExperiencesAsync(grants, token);
            Assert.Equal(Allowed, Assert.Single(lists.Experiences));
            Assert.Empty(lists.Blocked);
            Assert.Empty(lists.Owned);
            Assert.Equal(Other, Assert.Single((await http.GetRegionExperiencesAsync(grants, token)).Allowed));
            var updated = await http.UpdateRegionExperiencesAsync(grants, [Other], [Blocked], [Allowed], token);
            Assert.Equal(Other, updated.Default);
            Assert.Equal(Other, Assert.Single(updated.Allowed));
            Assert.Equal(Blocked, Assert.Single(updated.Blocked));
            Assert.Equal(Allowed, Assert.Single(updated.Trusted));
            Assert.Equal(Other, Assert.Single(await http.GetGroupExperiencesAsync(grants, Allowed, token)));
            Assert.Equal("Allow", await http.GetExperiencePreferenceAsync(grants, Allowed, token));
            Assert.Equal("Block", await http.GetExperiencePreferenceAsync(grants, Blocked, token));
            Assert.Null(await http.GetExperiencePreferenceAsync(grants, Other, token));
            Assert.Equal("Allow", await http.SetExperiencePreferenceAsync(grants, Other, "Allow", token));
            Assert.Equal("Block", await http.ForgetExperiencePreferenceAsync(grants, Other, token));
            var acquired = await http.AcquireAgentExperienceAsync(grants, token);
            Assert.True(acquired.CanPurchase);
            Assert.Equal(Other, Assert.Single(acquired.Experiences));
            Assert.True(await http.IsExperienceAdminAsync(grants, Allowed, token));
            Assert.False(await http.IsExperienceContributorAsync(grants, Allowed, token));
        }

        [Fact]
        public async Task HomeLocationPostsTheViewerBodyAndReadsStringOrBooleanSuccess()
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["HomeLocation"] = new("https://example.invalid/home") });
            var includeEcho = true;
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                var home = Assert.IsType<LlsdXml.Map>(body.Entries["HomeLocation"]);
                Assert.Equal(1, Assert.IsType<LlsdXml.Scalar<int>>(home.Entries["LocationId"]).Data);
                var position = Assert.IsType<LlsdXml.Map>(home.Entries["LocationPos"]);
                Assert.Equal(10.0, Assert.IsType<LlsdXml.Scalar<double>>(position.Entries["X"]).Data);
                return GridFixture.Ok(includeEcho
                    ? "<llsd><map><key>success</key><string>true</string><key>HomeLocation</key><map><key>LocationPos</key><map><key>X</key><integer>11</integer><key>Y</key><integer>22</integer><key>Z</key><integer>33</integer></map></map></map></llsd>"
                    : "<llsd><map><key>success</key><string>true</string></map></llsd>");
            }));

            var detailed = await http.SetHomeLocationDetailedAsync(grants, new System.Numerics.Vector3(10, 20, 30), new System.Numerics.Vector3(1, 0, 0), token);
            Assert.True(detailed.Success);
            Assert.Equal(new System.Numerics.Vector3(11, 22, 33), detailed.Position);
            includeEcho = false;
            Assert.False(await http.SetHomeLocationAsync(grants, new System.Numerics.Vector3(10, 20, 30), new System.Numerics.Vector3(1, 0, 0), token));
        }
    }
}
