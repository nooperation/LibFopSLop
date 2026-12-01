using System.Xml.Linq;
using LibFopSLop.Client;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task SendPostcardPostsTheViewerBodyAndUploadsTheJpeg()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4 };
            var uploads = 0;
            grid.SendPostcardHandler = async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType?.MediaType);
                var map = XElement.Parse(await request.Content.ReadAsStringAsync(ct)).Element("map")!;
                string Value(string key) => map.Elements("key").Single(item => item.Value == key)
                    .ElementsAfterSelf().First().Value;
                Assert.Equal("destination@example.invalid", Value("to"));
                Assert.Equal("Fixture Bot", Value("name"));
                Assert.Equal("Greetings", Value("subject"));
                Assert.Equal("Body text", Value("msg"));
                var position = map.Elements("key").Single(item => item.Value == "pos-global")
                    .ElementsAfterSelf().First();
                Assert.Equal("array", position.Name.LocalName);
                Assert.Equal(new[] { "128.5", "64.25", "30" },
                    position.Elements("real").Select(item => item.Value));
                return GridFixture.Ok(
                    "<llsd><map><key>uploader</key><string>https://example.invalid/postcard-uploader</string></map></llsd>");
            };
            grid.PostcardUploaderHandler = async (request, _) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("application/octet-stream", request.Content!.Headers.ContentType?.MediaType);
                Assert.Equal(jpeg, await request.Content.ReadAsByteArrayAsync());
                uploads++;
                return GridFixture.Ok("<llsd><map><key>state</key><string>complete</string></map></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.True(await client.Uploads.SendPostcardAsync("destination@example.invalid", "Fixture Bot",
                    "Greetings", "Body text", jpeg, 128.5, 64.25, 30, token));
                Assert.Equal(1, uploads);

                await Assert.ThrowsAsync<ArgumentException>(() =>
                    client.Uploads.SendPostcardAsync("", "Fixture Bot", "", "", jpeg, 0, 0, 0, token));
                await Assert.ThrowsAsync<ArgumentException>(() =>
                    client.Uploads.SendPostcardAsync("to@example.invalid", "", "", "", jpeg, 0, 0, 0, token));
                await Assert.ThrowsAsync<ArgumentException>(() =>
                    client.Uploads.SendPostcardAsync("to@example.invalid", "Name", "", "",
                        ReadOnlyMemory<byte>.Empty, 0, 0, 0, token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Uploads.SendPostcardAsync("to@example.invalid", "Name", "", "", jpeg,
                        double.NaN, 0, 0, token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SendPostcardWithoutTheCapabilityReportsFalse()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.False(await client.Uploads.SendPostcardAsync("to@example.invalid", "Name", "", "",
                    new byte[] { 1 }, 0, 0, 0, token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
