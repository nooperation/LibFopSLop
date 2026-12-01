using System.Buffers.Binary;
using System.Numerics;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task AbuseReportFallsBackToTheLegacyUserReportMessage()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var screenshot = Guid.NewGuid();
            var target = Guid.NewGuid();
            var abuser = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                var report = new AbuseReport(AbuseReportType.Complaint, 7, new Vector3(10, 20, 30), screenshot,
                    target, abuser, "Summary text", "Details text", "Fixture 1.0");
                await client.Agent.ReportAbuseAsync(report, token);
                var packet = await grid.Simulator.ExpectAsync(MessageId.UserReport, token);
                Assert.Equal((byte)AbuseReportType.Complaint, packet.Body[32]);
                Assert.Equal((byte)7, packet.Body[33]);
                Assert.Equal(10f, BinaryPrimitives.ReadSingleLittleEndian(packet.Body.AsSpan(34)));
                Assert.Equal(20f, BinaryPrimitives.ReadSingleLittleEndian(packet.Body.AsSpan(38)));
                Assert.Equal(30f, BinaryPrimitives.ReadSingleLittleEndian(packet.Body.AsSpan(42)));
                Assert.Equal((byte)0, packet.Body[46]);
                Assert.Equal(screenshot, new Guid(packet.Body.AsSpan(47, 16), bigEndian: true));
                Assert.Equal(target, new Guid(packet.Body.AsSpan(63, 16), bigEndian: true));
                Assert.Equal(abuser, new Guid(packet.Body.AsSpan(79, 16), bigEndian: true));
                Assert.Equal(1, packet.Body[95]); // empty AbuseRegionName is a single NUL
                Assert.Equal(0, packet.Body[96]);
                Assert.Equal(Guid.Empty, new Guid(packet.Body.AsSpan(97, 16), bigEndian: true));
                var offset = 113;
                Assert.Equal((byte)"Summary text".Length + 1, packet.Body[offset]);
                Assert.Equal("Summary text", System.Text.Encoding.UTF8.GetString(packet.Body, offset + 1, "Summary text".Length));
                offset += 1 + "Summary text".Length + 1;
                var detailLength = BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(offset));
                Assert.Equal("Details text".Length + 1, detailLength);
                Assert.Equal("Details text", System.Text.Encoding.UTF8.GetString(packet.Body, offset + 2, "Details text".Length));
                offset += 2 + detailLength;
                Assert.Equal((byte)"Fixture 1.0".Length + 1, packet.Body[offset]);
                Assert.Equal("Fixture 1.0", System.Text.Encoding.UTF8.GetString(packet.Body, offset + 1, "Fixture 1.0".Length));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AbuseReportUsesTheSendUserReportCapabilityWhenGranted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            XElement? posted = null;
            grid.UserReportHandler = async (request, cancellationToken) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                posted = XElement.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                return GridFixture.Ok("");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var abuser = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                var report = new AbuseReport(AbuseReportType.Bug, 3, new Vector3(1.5f, 2.5f, 3.5f), Guid.Empty,
                    Guid.Empty, abuser, "Cap summary", "Cap details", "Fixture 2.0");
                await client.Agent.ReportAbuseAsync(report, token);
                var map = Assert.IsType<XElement>(posted).Element("map")!;
                string Field(string key) => map.Elements("key").Single(element => element.Value == key).ElementsAfterSelf().First().Value;
                Assert.Equal("1", Field("report-type"));
                Assert.Equal("3", Field("category"));
                Assert.Equal(abuser.ToString("D"), Field("abuser-id"));
                Assert.Equal("Cap summary", Field("summary"));
                Assert.Equal("Cap details", Field("details"));
                Assert.Equal("Fixture 2.0", Field("version-string"));
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.UserReport, TimeSpan.FromMilliseconds(50), token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
        [Fact]
        public async Task AbuseReportWithScreenshotUploadsThroughTheScreenshotCapability()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var image = new byte[] { 0xFF, 0x4F, 0xFF, 0x51, 1, 2, 3 };
            var screenshot = Guid.NewGuid();
            var uploads = 0;
            grid.UserReportScreenshotHandler = async (request, cancellationToken) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                var map = XElement.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).Element("map")!;
                string Field(string key) => map.Elements("key").Single(element => element.Value == key)
                    .ElementsAfterSelf().First().Value;
                Assert.Equal(screenshot.ToString("D"), Field("screenshot-id"));
                Assert.Equal("Shot summary", Field("summary"));
                return GridFixture.Ok(
                    "<llsd><map><key>uploader</key><string>https://example.invalid/abuse-screenshot-uploader</string></map></llsd>");
            };
            grid.AbuseScreenshotUploaderHandler = async (request, _) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal(image, await request.Content!.ReadAsByteArrayAsync());
                uploads++;
                return GridFixture.Ok("<llsd><map><key>state</key><string>complete</string></map></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var report = new AbuseReport(AbuseReportType.Complaint, 4, new Vector3(2, 3, 4), screenshot,
                    Guid.Empty, Guid.NewGuid(), "Shot summary", "Shot details", "Fixture 3.0");
                await client.Agent.ReportAbuseAsync(report, image, token);
                Assert.Equal(1, uploads);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.UserReport, TimeSpan.FromMilliseconds(50), token));

                await Assert.ThrowsAsync<ArgumentException>(() =>
                    client.Agent.ReportAbuseAsync(report, ReadOnlyMemory<byte>.Empty, token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AbuseReportWithScreenshotWithoutTheCapabilityReportsCapabilityNotGranted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var posts = 0;
            grid.UserReportHandler = (request, _) =>
            {
                posts++;
                return Task.FromResult(GridFixture.Ok(""));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var report = new AbuseReport(AbuseReportType.Complaint, 4, new Vector3(2, 3, 4), Guid.Empty,
                    Guid.Empty, Guid.NewGuid(), "Summary", "Details", "Fixture 3.0");
                var error = await Assert.ThrowsAsync<GridException>(() =>
                    client.Agent.ReportAbuseAsync(report, new byte[] { 1 }, token));
                Assert.Equal(GridErrorCode.CapabilityNotGranted, error.Code);
                Assert.Equal(0, posts);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.UserReport, TimeSpan.FromMilliseconds(50), token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
