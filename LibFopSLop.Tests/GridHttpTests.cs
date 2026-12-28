using System.Net;
using System.Xml.Linq;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class GridHttpTests
    {
        [Fact]
        public async Task ServerReleaseNotesRedirectExposesTheLocationHeader()
        {
            var token = TestContext.Current.CancellationToken;
            var target = new Uri("https://release.example.invalid/notes/2026");
            using var http = new GridHttp(new StubHttpHandler((_, _) =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                response.Headers.Location = target;
                return Task.FromResult(response);
            }));
            var grants = new RegionCapabilities(new Dictionary<string, Uri>
            {
                ["ServerReleaseNotes"] = new("https://example.invalid/release-notes"),
            });
            var reply = await http.SendCapabilityAsync(grants, "ServerReleaseNotes", HttpMethod.Get, token, null, null, null, allowRedirect: true);
            Assert.Equal(302, reply.Status);
            Assert.Equal(target, reply.Location);
            Assert.Empty(reply.Body.ToArray());
        }

        [Fact]
        public async Task LoginBuildsLegacyRequestAndDecodesCircuitDetails()
        {
            using var grid = new GridHttp(new StubHttpHandler(async (request, token) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("https://login.agni.lindenlab.com/cgi-bin/login.cgi", request.RequestUri?.AbsoluteUri);
                Assert.Equal("text/xml", request.Content?.Headers.ContentType?.ToString());
                var body = await request.Content!.ReadAsStringAsync(token);
                Assert.StartsWith("<?xml version=\"1.0\"?>", body);
                var xml = XElement.Parse(body);
                Assert.Equal("login_to_simulator", xml.Element("methodName")?.Value);
                var members = xml.Descendants("member").ToDictionary(element => element.Element("name")!.Value, element => element.Element("value")!.Value);
                Assert.Equal("Example", members["first"]);
                Assert.Equal("Resident", members["last"]);
                Assert.Equal("$1$900150983cd24fb0d6963f7d28e17f72", members["passwd"]);
                Assert.Equal("uri:Example Region&128&64&25", members["start"]);
                var flags = xml.Descendants("member")
                    .Where(element => element.Element("value")?.Element("boolean") is not null)
                    .ToDictionary(element => element.Element("name")!.Value, element => element.Element("value")!.Value);
                Assert.Equal("0", flags["agree_to_tos"]);
                Assert.Equal("0", flags["read_critical"]);
                Assert.Equal("1", flags["extended_errors"]);
                return GridFixture.Ok(GridFixture.LoginResponse());
            }));

            var result = await grid.LoginAsync("Example", "abc", "Example Region/128/64/25", TestContext.Current.CancellationToken);

            Assert.Equal(GridFixture.Agent, result.Agent);
            Assert.Equal(GridFixture.Session, result.Session);
            Assert.Equal(GridFixture.SecureSession, result.SecureSession);
            Assert.Equal(GridFixture.CircuitCode, result.CircuitCode);
            Assert.Equal(GridFixture.Simulator, result.Simulator);
            Assert.Equal(GridFixture.RegionHandle, result.RegionHandle);
            Assert.Equal(GridFixture.Seed, result.Seed);
            Assert.Equal(GridFixture.AppearanceService, result.AppearanceService);
        }

        [Fact]
        public async Task AbsoluteAssetGetUsesTheAppearanceServiceUri()
        {
            var bytes = new byte[] { 1, 2, 3, 4 };
            Uri? requestedUri = null;
            string? accept = null;
            using var grid = new GridHttp(new StubHttpHandler((request, _) =>
            {
                requestedUri = request.RequestUri;
                accept = request.Headers.Accept.ToString();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bytes),
                });
            }));
            var uri = new Uri("https://appearance.example/texture/11111111-1111-1111-1111-111111111111/head/22222222-2222-2222-2222-222222222222");

            var result = await grid.GetAbsoluteAssetAsync(uri, TestContext.Current.CancellationToken);

            Assert.Equal(bytes, result);
            Assert.Equal(uri, requestedUri);
            Assert.Contains("image/x-j2c", accept);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task TheStartOfAnAbsoluteAssetIsAskedForByRange(bool serverKnowsRanges)
        {
            string? range = null;
            using var grid = new GridHttp(new StubHttpHandler((request, _) =>
            {
                range = request.Headers.Range?.ToString();
                var content = new ByteArrayContent(new byte[serverKnowsRanges ? 100 : 700]);
                if (serverKnowsRanges)
                {
                    content.Headers.TryAddWithoutValidation("Content-Range", "bytes 0-99/700");
                }

                return Task.FromResult(new HttpResponseMessage(serverKnowsRanges ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = content });
            }));

            var result = await grid.GetAbsoluteAssetStartAsync(new Uri("https://appearance.example/texture/a/head/b"), 100, TestContext.Current.CancellationToken);

            Assert.Equal("bytes=0-99", range);
            Assert.Equal(serverKnowsRanges, result.Partial);
            Assert.Equal(serverKnowsRanges == false, result.Complete);
            Assert.Equal(serverKnowsRanges ? 100 : 700, result.Bytes.Length);
        }

        [Fact]
        public async Task LoginReadsAccountBenefitsFromAStructReply()
        {
            var response = XElement.Parse(GridFixture.LoginResponse());
            var fields = response.Descendants("struct").First();
            fields.Add(BenefitsMember("<struct><member><name>texture_upload_cost</name><value><integer>10</integer></value></member><member><name>sound_upload_cost</name><value><integer>20</integer></value></member><member><name>large_texture_upload_cost</name><value><array><data><value><integer>60</integer></value><value><integer>50</integer></value></data></array></value></member></struct>"));
            using var grid = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok(response.ToString()))));

            var result = await grid.LoginAsync("Example", "abc", "last", TestContext.Current.CancellationToken);

            Assert.NotNull(result.Benefits);
            Assert.Equal(10, result.Benefits.TextureUploadCost);
            Assert.Equal(20, result.Benefits.SoundUploadCost);
            Assert.Null(result.Benefits.AnimationUploadCost);
            Assert.Equal(new[] { 50, 60 }, result.Benefits.LargeTextureUploadCosts);
        }

        [Fact]
        public async Task LoginToleratesAnLlsdStringOrMalformedBenefitsDocument()
        {
            var llsd = XElement.Parse(GridFixture.LoginResponse());
            llsd.Descendants("struct").First().Add(BenefitsMember("<string>&lt;llsd&gt;&lt;map&gt;&lt;key&gt;animation_upload_cost&lt;/key&gt;&lt;integer&gt;30&lt;/integer&gt;&lt;/map&gt;&lt;/llsd&gt;</string>"));
            using var encoded = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok(llsd.ToString()))));
            var parsed = await encoded.LoginAsync("Example", "abc", "last", TestContext.Current.CancellationToken);
            Assert.Equal(30, parsed.Benefits?.AnimationUploadCost);

            var broken = XElement.Parse(GridFixture.LoginResponse());
            broken.Descendants("struct").First().Add(BenefitsMember("<string>not an llsd document</string>"));
            using var invalid = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok(broken.ToString()))));
            var tolerated = await invalid.LoginAsync("Example", "abc", "last", TestContext.Current.CancellationToken);
            Assert.Null(tolerated.Benefits);
        }

        private static XElement BenefitsMember(string value)
        {
            return new XElement("member", new XElement("name", "account_level_benefits"), new XElement("value", XElement.Parse(value)));
        }
        [Theory]
        [InlineData("Sandbox%20-%20Weapons%20testing%20%28no%20damag/233/188/21", "uri:Sandbox - Weapons testing (no damag&233&188&21")]
        [InlineData("Sandbox - Weapons testing (no damag/233/188/21", "uri:Sandbox - Weapons testing (no damag&233&188&21")]
        [InlineData("Caf%C3%A9%20%2B%20%2520/1/2/3", "uri:Caf\u00e9 + %20&1&2&3")]
        [InlineData("A+B/1/2/3", "uri:A+B&1&2&3")]
        public async Task LoginDecodesOnlyTheRegionComponentOnce(string start, string expected)
        {
            using var grid = new GridHttp(new StubHttpHandler(async (request, token) =>
            {
                var xml = XElement.Parse(await request.Content!.ReadAsStringAsync(token));
                var location = xml.Descendants("member").Single(member => member.Element("name")!.Value == "start");
                Assert.Equal(expected, location.Element("value")!.Value);
                return GridFixture.Ok(GridFixture.LoginResponse());
            }));

            await grid.LoginAsync("Example", "abc", start, TestContext.Current.CancellationToken);
        }

        [Theory]
        [InlineData("Region%2FName/1/2/3")]
        [InlineData("Region%26Name/1/2/3")]
        [InlineData("Region%00Name/1/2/3")]
        public async Task LoginRejectsDecodedStartDelimitersAndControlCharacters(string start)
        {
            using var grid = new GridHttp(new StubHttpHandler((_, _) =>
                throw new InvalidOperationException("Invalid locations must not reach HTTP.")));

            var failure = await Assert.ThrowsAsync<GridException>(() =>
                grid.LoginAsync("Example", "abc", start, TestContext.Current.CancellationToken));

            Assert.Equal(GridErrorCode.InvalidStart, failure.Code);
        }

        [Theory]
        [InlineData("false", "key", GridErrorCode.LoginRejected)]
        [InlineData("false", "mfa_challenge", GridErrorCode.MfaRequired)]
        [InlineData("false", "tos", GridErrorCode.TermsRequired)]
        [InlineData("false", "critical", GridErrorCode.CriticalMessageRequired)]
        [InlineData("indeterminate", "", GridErrorCode.LoginContinuationNotSupported)]
        [InlineData("true", "", GridErrorCode.InvalidLoginResponse)]
        public async Task RejectionOrIncompleteLoginDoesNotExposeRemoteText(string status, string reason, GridErrorCode code)
        {
            const string RemoteText = "private response details";
            using var grid = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok(GridFixture.Response(
                ("login", "string", status), ("reason", "string", reason), ("message", "string", RemoteText))))));

            var failure = await Assert.ThrowsAsync<GridException>(() =>
                grid.LoginAsync("Example", "abc", "last", TestContext.Current.CancellationToken));

            Assert.Equal(code, failure.Code);
            Assert.DoesNotContain(RemoteText, failure.ToString());
            Assert.Null(failure.InnerException);
            if (code == GridErrorCode.LoginRejected)
            {
                // Only on request, for the user to read
                Assert.Equal((RemoteText, reason), (failure.ServerMessage, failure.LoginReason));
            }
        }

        [Fact]
        public async Task AnswersToTheGridsQuestionsGoWithTheNextLogin()
        {
            var requests = new List<Dictionary<string, string>>();
            using var grid = new GridHttp(new StubHttpHandler(async (request, token) =>
            {
                var xml = XElement.Parse(await request.Content!.ReadAsStringAsync(token));
                requests.Add(xml.Descendants("member").Where(member => member.Element("value")!.Element("array") is null)
                    .ToDictionary(member => member.Element("name")!.Value, member => member.Element("value")!.Value));
                return GridFixture.Ok(GridFixture.Response(
                    ("login", "string", "false"), ("reason", "string", "tos"), ("message", "string", "New terms"), ("mfa_hash", "string", "proof")));
            }));
            var token = TestContext.Current.CancellationToken;
            var credential = LoginCredential.FromPassword("abc");

            var failure = await Assert.ThrowsAsync<GridException>(() => grid.LoginAsync("Example", credential, "last", token));
            Assert.Equal((GridErrorCode.TermsRequired, "New terms", "proof"), (failure.Code, failure.ServerMessage, failure.MultifactorHash));
            await Assert.ThrowsAsync<GridException>(() => grid.LoginAsync("Example", credential, "last",
                new LoginAnswers { Token = "123456", MultifactorHash = "proof", AgreesToTerms = true, HasReadCriticalMessage = true }, token));

            string[] names = ["token", "mfa_hash", "agree_to_tos", "read_critical"];
            Assert.Equal(["", "", "0", "0"], names.Select(name => requests[0][name]));
            Assert.Equal(["123456", "proof", "1", "1"], names.Select(name => requests[1][name]));
        }

        [Fact]
        public async Task SeedPostsLlsdAndRejectsAnErrorMap()
        {
            using var grid = new GridHttp(new StubHttpHandler(async (request, token) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal(GridFixture.Seed, request.RequestUri);
                Assert.Equal("application/llsd+xml", request.Content?.Headers.ContentType?.ToString());
                var xml = XElement.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Equal("ServerReleaseNotes", xml.Element("array")?.Element("string")?.Value);
                return GridFixture.Ok("<llsd><map><key>error</key><string>private cap details</string></map></llsd>");
            }));

            var failure = await Assert.ThrowsAsync<GridException>(() =>
                grid.GrantSeedAsync(GridFixture.Login(), TestContext.Current.CancellationToken));

            Assert.Equal(GridErrorCode.SeedRejected, failure.Code);
            Assert.Equal(200, failure.HttpStatus);
            Assert.DoesNotContain("private cap details", failure.Message);
        }

        [Fact]
        public async Task LoginDoesNotFollowRedirect()
        {
            var requests = 0;
            using var grid = new GridHttp(new StubHttpHandler((_, _) =>
            {
                requests++;
                var response = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
                response.Headers.Location = new Uri("https://example.invalid/redirect");
                return Task.FromResult(response);
            }));

            var failure = await Assert.ThrowsAsync<GridException>(() =>
                grid.LoginAsync("Example", "abc", "last", TestContext.Current.CancellationToken));

            Assert.Equal(GridErrorCode.RedirectNotSupported, failure.Code);
            Assert.Equal(307, failure.HttpStatus);
            Assert.Equal(1, requests);
        }

        [Theory]
        [InlineData("<string />")]
        [InlineData("<undef />")]
        [InlineData("<uri>https://example.invalid/notes</uri>")]
        [InlineData("<boolean>true</boolean>")]
        [InlineData("<map><key>metadata</key><array><integer>1</integer></array></map>")]
        public async Task OptionalSeedCapabilityAllowsLlsdValuesWithoutConsumingThem(string capability)
        {
            using var grid = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok($"<llsd><map><key>ServerReleaseNotes</key>{capability}</map></llsd>"))));

            await grid.GrantSeedAsync(GridFixture.Login(), TestContext.Current.CancellationToken);
        }

        [Theory]
        [InlineData("<html />", GridErrorCode.SeedResponseNotLlsd)]
        [InlineData("<llsd><array /></llsd>", GridErrorCode.SeedResponseNotMap)]
        [InlineData("<llsd><map><key>notes</key></map></llsd>", GridErrorCode.SeedResponseMissingValue)]
        [InlineData("<llsd><map><key>notes</key><unknown /></map></llsd>", GridErrorCode.SeedResponseUnexpectedValue)]
        [InlineData("<llsd><map><key>notes</key><integer>not-an-integer</integer></map></llsd>", GridErrorCode.SeedResponseUnexpectedValue)]
        [InlineData("<llsd><map>", GridErrorCode.InvalidSeedResponse)]
        public async Task InvalidSeedShapeIsRejectedWithSafeCode(string response, GridErrorCode expected)
        {
            using var grid = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok(response))));

            var failure = await Assert.ThrowsAsync<GridException>(() =>
                grid.GrantSeedAsync(GridFixture.Login(), TestContext.Current.CancellationToken));

            Assert.Equal(expected, failure.Code);
            Assert.Equal(200, failure.HttpStatus);
        }

        [Fact]
        public async Task EndedResponsePreservesClassificationWithoutTheExceptionMessage()
        {
            const string RemoteText = "private HTTP exception details";
            using var grid = new GridHttp(new StubHttpHandler((_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.ResponseEnded, RemoteText))));

            var failure = await Assert.ThrowsAsync<GridException>(() =>
                grid.LoginAsync("Example", "abc", "last", TestContext.Current.CancellationToken));

            Assert.Equal(GridErrorCode.TransportFailure, failure.Code);
            Assert.Equal(HttpRequestError.ResponseEnded, failure.RequestError);
            Assert.Null(failure.HttpStatus);
            Assert.Null(failure.InnerException);
            Assert.DoesNotContain(RemoteText, failure.ToString());
        }

        [Fact]
        public async Task ResponseBodyFailureRetainsTheObservedStatus()
        {
            using var grid = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new TruncatedContent(),
            })));

            var failure = await Assert.ThrowsAsync<GridException>(() =>
                grid.LoginAsync("Example", "abc", "last", TestContext.Current.CancellationToken));

            Assert.Equal(GridErrorCode.TransportFailure, failure.Code);
            Assert.Equal(200, failure.HttpStatus);
            Assert.Null(failure.InnerException);
        }

        private sealed class TruncatedContent : HttpContent
        {
            protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            {
                return Task.FromException(new HttpRequestException(HttpRequestError.ResponseEnded, "Truncated test content"));
            }

            protected override bool TryComputeLength(out long length)
            {
                length = 0;
                return false;
            }
        }
    }
}
