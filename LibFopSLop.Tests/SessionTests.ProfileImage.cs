using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        // A 32x32 solid JPEG 2000 image generated locally for framing checks; not a live-grid asset.
        private const string ProfileImageFixture = "AAAADGpQICANCocKAAAAFGZ0eXBqcDIgAAAAAGpwMiAAAAAtanAyaAAAABZpaGRyAAAAIAAAACAAAwgHAAAAAAAPY29scgEAAAAAABAAAAC7anAyY/9P/1EALwAAAAAAIAAAACAAAAAAAAAAAAAAAQAAAAEAAAAAAAAAAAAAAwcBAQcBAQcBAf9SAAwAAAABAAYCAgAA/1wAKSJ/IH7gfuB+oHbwdvB2wG8AbwBu4GdQZ1BnaFAFUAVQR1fTV9NXYv9kABEAAUxhdmM2MS4xOS4xMDD/kAAKAAAAAAAyAAH/k8/8AAwF6H/D+QMFhL/D+QIAdAAAAAAAAAAAAAAAAAAAAAAAAP/Z";

        [Fact]
        public async Task ProfileImageUploadUsesTwoStageCapabilityAndConfirmsAssetReadback()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var image = Convert.FromBase64String(ProfileImageFixture);
            var assetId = Guid.Parse("11111111-2222-3333-4444-555555555555");
            var issued = 0;
            var uploads = 0;
            grid.ProfileImageHandler = async (request, ct) =>
            {
                if (request.RequestUri!.AbsolutePath == "/profile-image")
                {
                    Assert.Equal(HttpMethod.Post, request.Method);
                    Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType?.MediaType);
                    var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content.ReadAsStringAsync(ct))));
                    var field = Assert.Single(body.Entries);
                    Assert.Equal("profile-image-asset", field.Key);
                    Assert.Equal("sl_image_id", Assert.IsType<LlsdXml.Scalar<string>>(field.Value).Data);
                    issued++;
                    return GridFixture.Ok($"<llsd><map><key>uploader</key><string>https://example.invalid/profile-image-upload?attempt={issued}</string></map></llsd>");
                }

                Assert.Equal("/profile-image-upload", request.RequestUri.AbsolutePath);
                Assert.Equal($"?attempt={issued}", request.RequestUri.Query);
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("application/jp2", request.Content!.Headers.ContentType?.MediaType);
                Assert.Equal(image, await request.Content.ReadAsByteArrayAsync(ct));
                uploads++;
                return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_asset</key><uuid>{assetId:D}</uuid></map></llsd>");
            };
            grid.ResidentProfileHandler = (request, ct) =>
            {
                Assert.Equal($"/profile/{GridFixture.Agent:D}", request.RequestUri!.AbsolutePath);
                Assert.Equal(HttpMethod.Get, request.Method);
                var currentImage = uploads > 0 ? $"<key>sl_image_id</key><uuid>{assetId:D}</uuid>" : "<key>sl_image_id</key><uuid>99999999-8888-7777-6666-555555555555</uuid>";
                return Task.FromResult(GridFixture.Ok($"<llsd><map><key>id</key><uuid>{GridFixture.Agent:D}</uuid>{currentImage}</map></llsd>"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var profile = await client.Avatar.UploadProfileImageAsync(image, ProfileImageKind.SecondLife, token);
                Assert.Equal(1, issued);
                Assert.Equal(1, uploads);
                Assert.Equal(assetId, profile.ImageId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ProfileImageUploadFollowsHttpsRedirectsForBothStages()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var image = Convert.FromBase64String(ProfileImageFixture);
            var assetId = Guid.Parse("22222222-3333-4444-5555-666666666666");
            var uploads = 0;
            grid.ProfileImageHandler = async (request, ct) =>
            {
                switch (request.RequestUri!.AbsolutePath)
                {
                    case "/profile-image":
                        return Redirect("https://example.invalid/profile-image-redirected");
                    case "/profile-image-redirected":
                        return GridFixture.Ok($"<llsd><map><key>uploader</key><string>https://example.invalid/profile-image-upload-redirect</string></map></llsd>");
                    case "/profile-image-upload-redirect":
                        return Redirect("https://example.invalid/profile-image-upload-final");
                    case "/profile-image-upload-final":
                        Assert.Equal(HttpMethod.Post, request.Method);
                        Assert.Equal("application/jp2", request.Content!.Headers.ContentType?.MediaType);
                        Assert.Equal(image, await request.Content.ReadAsByteArrayAsync(ct));
                        uploads++;
                        return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_asset</key><uuid>{assetId:D}</uuid></map></llsd>");
                    default:
                        throw new Xunit.Sdk.XunitException("Unexpected profile image path " + request.RequestUri.AbsolutePath);
                }
            };
            grid.ResidentProfileHandler = (request, _) =>
                Task.FromResult(GridFixture.Ok($"<llsd><map><key>id</key><uuid>{GridFixture.Agent:D}</uuid>" +
                    $"<key>sl_image_id</key><uuid>{assetId:D}</uuid></map></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var profile = await client.Avatar.UploadProfileImageAsync(image, ProfileImageKind.SecondLife, token);
                Assert.Equal(1, uploads);
                Assert.Equal(assetId, profile.ImageId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }

            static HttpResponseMessage Redirect(string location)
            {
                var response = new HttpResponseMessage(System.Net.HttpStatusCode.Found);
                response.Headers.Location = new Uri(location);
                return response;
            }
        }

        [Fact]
        public async Task ProfileImageUploadRejectsNonHttpsRedirects()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.ProfileImageHandler = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/profile-image"
                ? Redirect("http://example.invalid/cleartext")
                : throw new Xunit.Sdk.XunitException("The cleartext redirect must not be followed."));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<ArgumentException>(() =>
                    client.Avatar.UploadProfileImageAsync(Convert.FromBase64String(ProfileImageFixture), ProfileImageKind.SecondLife, token));
                Assert.Contains("HTTPS", error.Message, StringComparison.Ordinal);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }

            static HttpResponseMessage Redirect(string location)
            {
                var response = new HttpResponseMessage(System.Net.HttpStatusCode.Found);
                response.Headers.Location = new Uri(location);
                return response;
            }
        }

        [Fact]
        public async Task FirstLifeProfileImageUploadNamesTheFirstLifeField()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var image = Convert.FromBase64String(ProfileImageFixture);
            var assetId = Guid.Parse("12121212-3434-5656-7878-909090909090");
            var uploads = 0;
            grid.ProfileImageHandler = async (request, ct) =>
            {
                if (request.RequestUri!.AbsolutePath == "/profile-image")
                {
                    var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                    Assert.Equal("fl_image_id", Assert.IsType<LlsdXml.Scalar<string>>(Assert.Single(body.Entries).Value).Data);
                    return GridFixture.Ok("<llsd><map><key>uploader</key><string>https://example.invalid/profile-image-upload</string></map></llsd>");
                }

                uploads++;
                Assert.Equal(image, await request.Content!.ReadAsByteArrayAsync(ct));
                return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_asset</key><uuid>{assetId:D}</uuid></map></llsd>");
            };
            grid.ResidentProfileHandler = (request, ct) => Task.FromResult(uploads > 0
                ? GridFixture.Ok($"<llsd><map><key>id</key><uuid>{GridFixture.Agent:D}</uuid><key>fl_image_id</key><uuid>{assetId:D}</uuid><key>sl_image_id</key><uuid>99999999-8888-7777-6666-555555555555</uuid></map></llsd>")
                : GridFixture.Ok($"<llsd><map><key>id</key><uuid>{GridFixture.Agent:D}</uuid></map></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var profile = await client.Avatar.UploadProfileImageAsync(image, ProfileImageKind.FirstLife, token);
                Assert.Equal(assetId, profile.FirstLifeImageId);
                Assert.Equal(Guid.Parse("99999999-8888-7777-6666-555555555555"), profile.ImageId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task RejectedProfileImageUploadRequestsAFreshUploaderBeforeSucceeding()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var image = Convert.FromBase64String(ProfileImageFixture);
            var assetId = Guid.Parse("22222222-3333-4444-5555-666666666666");
            var issued = 0;
            var uploads = 0;
            grid.ProfileImageHandler = async (request, ct) =>
            {
                if (request.RequestUri!.AbsolutePath == "/profile-image")
                {
                    issued++;
                    return GridFixture.Ok($"<llsd><map><key>uploader</key><string>https://example.invalid/profile-image-upload?attempt={issued}</string></map></llsd>");
                }

                uploads++;
                Assert.Equal($"?attempt={uploads}", request.RequestUri.Query);
                await request.Content!.ReadAsByteArrayAsync(ct);
                return uploads == 1
                    ? GridFixture.Ok("<llsd><map><key>state</key><string>failed</string><key>message</key><string>image too large</string></map></llsd>")
                    : GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_asset</key><uuid>{assetId:D}</uuid></map></llsd>");
            };
            grid.ResidentProfileHandler = (request, ct) => Task.FromResult(uploads > 1
                ? GridFixture.Ok($"<llsd><map><key>id</key><uuid>{GridFixture.Agent:D}</uuid><key>sl_image_id</key><uuid>{assetId:D}</uuid></map></llsd>")
                : GridFixture.Ok($"<llsd><map><key>id</key><uuid>{GridFixture.Agent:D}</uuid></map></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var uploading = client.Avatar.UploadProfileImageAsync(image, ProfileImageKind.SecondLife, token);
                await AdvanceDelayAsync(grid, token, TimeSpan.FromSeconds(1));
                var profile = await uploading;
                Assert.Equal(2, issued);
                Assert.Equal(2, uploads);
                Assert.Equal(assetId, profile.ImageId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ProfileImageUploadGivesUpAfterThreeRejectedAttemptsAndReportsTheServerMessage()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var image = Convert.FromBase64String(ProfileImageFixture);
            var issued = 0;
            grid.ProfileImageHandler = async (request, ct) =>
            {
                if (request.RequestUri!.AbsolutePath == "/profile-image")
                {
                    issued++;
                    return GridFixture.Ok($"<llsd><map><key>uploader</key><string>https://example.invalid/profile-image-upload?attempt={issued}</string></map></llsd>");
                }

                await request.Content!.ReadAsByteArrayAsync(ct);
                return GridFixture.Ok("<llsd><map><key>state</key><string>failed</string><key>message</key><string>invalid codestream</string></map></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var updates = client.Subscribe<ResidentProfileUpdateUnconfirmedEvent>();
            await using var reader = updates.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var uploading = client.Avatar.UploadProfileImageAsync(image, ProfileImageKind.SecondLife, token);
                await AdvanceDelayAsync(grid, token, TimeSpan.FromSeconds(1));
                await AdvanceDelayAsync(grid, token, TimeSpan.FromSeconds(1));
                var error = await Assert.ThrowsAsync<ProfileImageUploadException>(() => uploading);
                Assert.Equal("ProfileImageUploadFailed", error.Code);
                Assert.Equal("invalid codestream", error.Detail);
                Assert.Equal(3, issued);
                var update = await ExpectEventAsync<ResidentProfileUpdateUnconfirmedEvent>(reader, item => item.Code == "ProfileImageUploadFailed");
                Assert.Equal(ResidentProfileField.SecondLifeImage, update.Field);
                Assert.Equal(GridFixture.Agent, update.AgentId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ProfileImageUploadFailsWithoutTheUploaderCapability()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var image = Convert.FromBase64String(ProfileImageFixture);
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<ProfileImageUploadException>(() => client.Avatar.UploadProfileImageAsync(image, ProfileImageKind.SecondLife, token));
                Assert.Equal("ProfileImageCapabilityNotGranted", error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("<llsd><map><key>uploader</key><string>http://example.invalid/profile-image-upload</string></map></llsd>")]
        [InlineData("<llsd><map><key>uploader</key><string>not a url</string></map></llsd>")]
        [InlineData("<llsd><map><key>uploader</key><string></string></map></llsd>")]
        [InlineData("<llsd><map><key>other</key><string>value</string></map></llsd>")]
        public async Task ProfileImageUploaderMustBeAnAbsoluteHttpsUrl(string response)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var image = Convert.FromBase64String(ProfileImageFixture);
            var issued = 0;
            grid.ProfileImageHandler = (request, ct) =>
            {
                issued++;
                return Task.FromResult(GridFixture.Ok(response));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<ProfileImageUploadException>(() => client.Avatar.UploadProfileImageAsync(image, ProfileImageKind.SecondLife, token));
                Assert.Equal("ProfileImageUploaderInvalid", error.Code);
                Assert.Equal(1, issued);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ProfileImageUploadRejectsEmptyAndNonJpeg2000PayloadsBeforeAnyRequest()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var issued = 0;
            grid.ProfileImageHandler = (request, ct) =>
            {
                issued++;
                return Task.FromResult(GridFixture.Ok("<llsd><map><key>uploader</key><string>https://example.invalid/profile-image-upload</string></map></llsd>"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var empty = await Assert.ThrowsAsync<ProfileImageUploadException>(() => client.Avatar.UploadProfileImageAsync(ReadOnlyMemory<byte>.Empty, ProfileImageKind.SecondLife, token));
                Assert.Equal("ProfileImageEmpty", empty.Code);
                var png = await Assert.ThrowsAsync<ProfileImageUploadException>(() => client.Avatar.UploadProfileImageAsync(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, ProfileImageKind.SecondLife, token));
                Assert.Equal("ProfileImageNotJpeg2000", png.Code);
                Assert.Equal(0, issued);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ProfileImageUploadAcceptsARawJpeg2000Codestream()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var codestream = new byte[] { 0xFF, 0x4F, 0xFF, 0x51, 0x00 };
            var assetId = Guid.Parse("44444444-5555-6666-7777-888888888888");
            var uploads = 0;
            grid.ProfileImageHandler = async (request, ct) =>
            {
                if (request.RequestUri!.AbsolutePath == "/profile-image")
                {
                    return GridFixture.Ok("<llsd><map><key>uploader</key><string>https://example.invalid/profile-image-upload</string></map></llsd>");
                }

                uploads++;
                Assert.Equal(codestream, await request.Content!.ReadAsByteArrayAsync(ct));
                return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_asset</key><uuid>{assetId:D}</uuid></map></llsd>");
            };
            grid.ResidentProfileHandler = (request, ct) => Task.FromResult(uploads > 0
                ? GridFixture.Ok($"<llsd><map><key>id</key><uuid>{GridFixture.Agent:D}</uuid><key>sl_image_id</key><uuid>{assetId:D}</uuid></map></llsd>")
                : GridFixture.Ok($"<llsd><map><key>id</key><uuid>{GridFixture.Agent:D}</uuid></map></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var profile = await client.Avatar.UploadProfileImageAsync(codestream, ProfileImageKind.SecondLife, token);
                Assert.Equal(assetId, profile.ImageId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ProfileImageAssignmentAndRemovalWriteOnlyTheImageFieldAndRequireReadback()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var assetId = Guid.Parse("33333333-4444-5555-6666-777777777777");
            Guid? stored = Guid.Parse("88888888-9999-aaaa-bbbb-cccccccccccc");
            var writes = 0;
            grid.ResidentProfileHandler = async (request, ct) =>
            {
                Assert.Equal($"/profile/{GridFixture.Agent:D}", request.RequestUri!.AbsolutePath);
                if (request.Method == HttpMethod.Put)
                {
                    writes++;
                    var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                    var field = Assert.Single(body.Entries);
                    Assert.Equal("sl_image_id", field.Key);
                    var uuid = Assert.IsType<LlsdXml.Scalar<Guid>>(field.Value).Data;
                    stored = uuid == Guid.Empty ? null : uuid;
                    return GridFixture.Ok("");
                }

                var image = stored is { } current ? $"<key>sl_image_id</key><uuid>{current:D}</uuid>" : "";
                return GridFixture.Ok($"<llsd><map><key>id</key><uuid>{GridFixture.Agent:D}</uuid>{image}</map></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var assigned = await client.Avatar.SetProfileImageAsync(assetId, ProfileImageKind.SecondLife, token);
                Assert.Equal(assetId, assigned.ImageId);
                var removed = await client.Avatar.RemoveProfileImageAsync(ProfileImageKind.SecondLife, token);
                Assert.Null(removed.ImageId);
                Assert.Equal(2, writes);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

    }
}
