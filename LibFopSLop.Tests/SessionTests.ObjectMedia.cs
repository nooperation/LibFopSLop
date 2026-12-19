using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ObjectMediaReadsEveryFaceThroughTheCapability()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            XElement? captured = null;
            grid.ObjectMediaHandler = async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType?.MediaType);
                captured = XElement.Parse(await request.Content.ReadAsStringAsync(ct));
                return GridFixture.Ok(ObjectMediaDocument(s_objectId, version: 7, ("https://example.invalid/one", true, new[] { "example.invalid" })));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var events = client.Subscribe<ObjectMediaUpdatedEvent>();
            await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var media = await client.Objects.GetMediaAsync(s_objectId, token);
                var request = captured!;
                Assert.Equal("GET", request.Element("map")?.Element("string")?.Value);
                Assert.Equal(s_objectId, Guid.Parse(request.Descendants("uuid").Single().Value));
                Assert.Equal(s_objectId, media.ObjectId);
                Assert.Equal(7, media.Version);
                var face = Assert.Single(media.Faces);
                Assert.Equal("https://example.invalid/one", face.HomeUrl);
                Assert.True(face.AutoPlay);
                Assert.False(face.AutoLoop);
                Assert.True(face.WhitelistEnable);
                Assert.Equal(new[] { "example.invalid" }, face.Whitelist);
                Assert.Equal(4, face.PermsInteract);
                Assert.True(await reader.MoveNextAsync());
                Assert.Equal(media, reader.Current.Media);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectMediaUpdateSendsEveryFaceThenConfirmsTheReadback()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var updates = 0;
            string? verb = null;
            XElement? captured = null;
            string? updateBody = null;
            grid.ObjectMediaHandler = async (request, ct) =>
            {
                captured = XElement.Parse(await request.Content!.ReadAsStringAsync(ct));
                verb = captured.Element("map")?.Element("string")?.Value;
                if (verb == "UPDATE")
                {
                    updates++;
                    updateBody = captured.ToString();
                    return GridFixture.Ok("");
                }

                return GridFixture.Ok(ObjectMediaDocument(s_objectId, version: 8, ("https://example.invalid/two", false, [])));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var request = new ObjectMediaEntry
                {
                    HomeUrl = "https://example.invalid/two",
                    AutoLoop = false,
                    AutoPlay = false,
                    PermsControl = 4,
                };
                var media = await client.Objects.SetMediaAsync(s_objectId, [request], token);
                Assert.Equal(1, updates);
                Assert.Equal(8, media.Version);
                Assert.NotNull(updateBody);
                Assert.Contains("UPDATE", updateBody);
                Assert.Contains("https://example.invalid/two", updateBody);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("x-mv:0000000012/7d1c2c05-1111-2222-3333-444455556666", 12)]
        [InlineData("x-mv:0000000000/00000000-0000-0000-0000-000000000000", 0)]
        [InlineData("x-mv:42", 42)]
        [InlineData("17", 17)]
        [InlineData("", 0)]
        [InlineData(null, 0)]
        [InlineData("http://example.invalid/", 0)]
        public void ObjectMediaVersionStringsParseLikeTheViewer(string? text, int expected)
        {
            Assert.Equal(expected, GridHttp.ParseMediaVersion(text));
        }

        [Fact]
        public async Task ObjectMediaFacesWithoutMediaStayUndefinedInBothDirections()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            string? updateBody = null;
            var document = $"""
                <llsd><map>
                <key>object_id</key><uuid>{s_objectId:D}</uuid>
                <key>object_media_version</key><string>x-mv:0000000003/00000000-0000-0000-0000-000000000000</string>
                <key>object_media_data</key><array>
                <undef />
                <map><key>home_url</key><string>https://example.invalid/face1</string><key>current_url</key><string>https://example.invalid/face1</string><key>whitelist</key><array /></map>
                </array>
                </map></llsd>
                """;
            grid.ObjectMediaHandler = async (request, ct) =>
            {
                var body = await request.Content!.ReadAsStringAsync(ct);
                if (body.Contains("UPDATE", StringComparison.Ordinal))
                {
                    updateBody = body;
                    return GridFixture.Ok("");
                }

                return GridFixture.Ok(document);
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var media = await client.Objects.GetMediaAsync(s_objectId, token);
                Assert.Equal(3, media.Version);
                Assert.False(media.Faces[0].HasMedia);
                Assert.Same(ObjectMediaEntry.None, media.Faces[0]);
                Assert.True(media.Faces[1].HasMedia);

                await client.Objects.SetMediaAsync(s_objectId, media.Faces, token);
                var update = XElement.Parse(updateBody!);
                var faces = update.Descendants("array").First().Elements().ToArray();
                Assert.Equal(2, faces.Length);
                Assert.Equal("undef", faces[0].Name.LocalName);
                Assert.Equal("map", faces[1].Name.LocalName);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectMediaUpdateFailsWhenTheReadbackDiffers()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.ObjectMediaHandler = async (request, ct) =>
            {
                var body = XElement.Parse(await request.Content!.ReadAsStringAsync(ct));
                return body.Element("map")?.Element("string")?.Value == "UPDATE"
                    ? GridFixture.Ok("")
                    : GridFixture.Ok(ObjectMediaDocument(s_objectId, version: 9, ("https://example.invalid/other", false, [])));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<ObjectMediaException>(() => client.Objects.SetMediaAsync(s_objectId,
                    [new ObjectMediaEntry { HomeUrl = "https://example.invalid/wanted" }], token));
                Assert.Equal("ObjectMediaReadbackMismatch", error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectMediaErrorsAndInvalidUrlsAreReported()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.ObjectMediaHandler = (_, _) => Task.FromResult(GridFixture.Ok("""
                <llsd><map><key>error</key><map><key>code</key><string>403</string><key>message</key><string>denied</string></map></map></llsd>
                """));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var rejected = await Assert.ThrowsAsync<ObjectMediaException>(() => client.Objects.GetMediaAsync(s_objectId, token));
                Assert.Equal("ObjectMediaRejected", rejected.Code);
                var invalid = await Assert.ThrowsAsync<ObjectMediaException>(() => client.Objects.SetMediaAsync(s_objectId, [new ObjectMediaEntry { HomeUrl = "javascript:alert(1)" }], token));
                Assert.Equal("ObjectMediaUrlInvalid", invalid.Code);
                await Assert.ThrowsAsync<ObjectMediaException>(() => client.Objects.SetMediaAsync(s_objectId, [], token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Objects.NavigateMediaAsync(s_objectId, -1, "https://example.invalid", token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectMediaNavigateSendsTheFaceAndUrl()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            string? captured = null;
            grid.ObjectMediaHandler = async (request, ct) =>
            {
                Assert.Equal("/object-media-navigate", request.RequestUri!.AbsolutePath);
                captured = await request.Content!.ReadAsStringAsync(ct);
                return GridFixture.Ok("");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var events = client.Subscribe<ObjectMediaNavigatedEvent>();
            await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Objects.NavigateMediaAsync(s_objectId, 3, "https://example.invalid/page", token);
                var body = XElement.Parse(captured!);
                var strings = body.Descendants("string").Select(element => element.Value).ToArray();
                Assert.Equal(new[] { "https://example.invalid/page" }, strings);
                Assert.Equal(s_objectId, Guid.Parse(body.Descendants("uuid").Single().Value));
                Assert.Equal("3", body.Descendants("integer").Single().Value);
                Assert.True(await reader.MoveNextAsync());
                Assert.Equal(3, reader.Current.Face);
                Assert.Equal("https://example.invalid/page", reader.Current.Url);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectMediaNavigatePermissionDenialBouncesTheFace()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.ObjectMediaHandler = (_, _) => Task.FromResult(GridFixture.Ok("""
                <llsd><map><key>error</key><map><key>code</key><integer>8002</integer>
                <key>message</key><string>denied</string></map></map></llsd>
                """));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var failures = client.Subscribe<ObjectMediaNavigateFailedEvent>();
            await using var reader = failures.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var result = await client.Objects.NavigateMediaAsync(s_objectId, 2, "https://example.invalid/denied", token);
                Assert.Equal(ObjectMediaNavigateOutcome.Bounced, result.Outcome);
                Assert.Equal(8002, result.ErrorCode);
                Assert.Equal("denied", result.ErrorMessage);
                Assert.True(await reader.MoveNextAsync());
                Assert.Equal(ObjectMediaNavigateOutcome.Bounced, reader.Current.Outcome);
                Assert.Equal(2, reader.Current.Face);
                Assert.Equal("https://example.invalid/denied", reader.Current.Url);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectMediaNavigateRetriesServiceUnavailableFourTimesThenRejectsWithoutBouncing()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.UseImmediateCapabilityRetry();
            var attempts = 0;
            grid.ObjectMediaHandler = (_, _) =>
            {
                Interlocked.Increment(ref attempts);
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var result = await client.Objects.NavigateMediaAsync(s_objectId, 0, "https://example.invalid/unavailable", token);
                Assert.Equal(4, attempts);
                Assert.Equal(ObjectMediaNavigateOutcome.Rejected, result.Outcome);
                Assert.Equal(503, result.ErrorCode);
                Assert.Equal("ServiceUnavailable", result.ErrorMessage);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectMediaNavigateTransportFailureBouncesTheFace()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.ObjectMediaHandler = (_, _) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var result = await client.Objects.NavigateMediaAsync(s_objectId, 1, "https://example.invalid/failure", token);
                Assert.Equal(ObjectMediaNavigateOutcome.Bounced, result.Outcome);
                Assert.Equal(500, result.ErrorCode);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectMediaNavigateSuccessIsAccepted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.ObjectMediaHandler = (_, _) => Task.FromResult(GridFixture.Ok(""));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var result = await client.Objects.NavigateMediaAsync(s_objectId, 0, "https://example.invalid/accepted", token);
                Assert.Equal(ObjectMediaNavigateOutcome.Accepted, result.Outcome);
                Assert.Null(result.ErrorCode);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static string ObjectMediaDocument(Guid objectId, int version, params (string HomeUrl, bool AutoPlay, string[] Whitelist)[] faces)
        {
            var entries = faces.Select(face => $"""
                <map><key>alt_image_enable</key><boolean>false</boolean>
                <key>controls</key><integer>0</integer>
                <key>current_url</key><string>{face.HomeUrl}</string>
                <key>home_url</key><string>{face.HomeUrl}</string>
                <key>auto_loop</key><boolean>false</boolean>
                <key>auto_play</key><boolean>{(face.AutoPlay ? "true" : "false")}</boolean>
                <key>auto_scale</key><boolean>false</boolean>
                <key>auto_zoom</key><boolean>false</boolean>
                <key>first_click_interact</key><boolean>false</boolean>
                <key>width_pixels</key><integer>0</integer>
                <key>height_pixels</key><integer>0</integer>
                <key>whitelist_enable</key><boolean>{(face.Whitelist.Length > 0 ? "true" : "false")}</boolean>
                <key>whitelist</key><array>{string.Concat(face.Whitelist.Select(item => $"<string>{item}</string>"))}</array>
                <key>perms_interact</key><integer>4</integer>
                <key>perms_control</key><integer>4</integer>
                </map>
                """);
            return $"""
                <llsd><map>
                <key>object_id</key><uuid>{objectId:D}</uuid>
                <key>object_media_version</key><string>{version}</string>
                <key>object_media_data</key><array>{string.Concat(entries)}</array>
                </map></llsd>
                """;
        }
    }
}
