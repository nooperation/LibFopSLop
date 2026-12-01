using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task AttachmentResourcesReadsPerObjectAndSummaryAmounts()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var first = new Guid("11111111-2222-3333-4444-555555555555");
            var second = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");
            grid.AttachmentResourcesHandler = (request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                return Task.FromResult(GridFixture.Ok($"""
                    <llsd><map>
                    <key>attachments</key><array><map>
                    <key>location</key><string>worn</string>
                    <key>objects</key><array>
                    <map><key>id</key><uuid>{first:D}</uuid><key>name</key><string>Hair script</string>
                    <key>resources</key><map><key>memory</key><integer>2048</integer><key>urls</key><integer>3</integer></map></map>
                    <map><key>id</key><uuid>{second:D}</uuid><key>name</key><string>Plain script</string>
                    <key>resources</key><map/></map>
                    </array></map></array>
                    <key>summary</key><map>
                    <key>used</key><array>
                    <map><key>type</key><string>urls</string><key>amount</key><integer>3</integer></map>
                    <map><key>type</key><string>memory</string><key>amount</key><integer>2048</integer></map>
                    </array>
                    <key>available</key><array>
                    <map><key>type</key><string>urls</string><key>amount</key><integer>10</integer></map>
                    <map><key>type</key><string>memory</string><key>amount</key><integer>4096</integer></map>
                    </array>
                    </map>
                    </map></llsd>
                    """));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var resources = await client.Appearance.GetAttachmentResourcesAsync(token);
                var entry = Assert.Single(resources.Attachments);
                Assert.Equal("worn", entry.Location);
                Assert.Equal(2, entry.Objects.Count);
                Assert.Equal(new AttachmentResourceObject(first, "Hair script", 2048, 3), entry.Objects[0]);
                Assert.Equal(new AttachmentResourceObject(second, "Plain script", 0, 0), entry.Objects[1]);

                Assert.NotNull(resources.Summary);
                Assert.Equal((2048L, 4096L, 3, 10),
                    (resources.Summary!.MemoryUsedBytes, resources.Summary.MemoryAvailableBytes,
                        resources.Summary.UrlsUsed, resources.Summary.UrlsAvailable));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AttachmentResourcesWithoutTheCapabilityReportsCapabilityNotGranted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<GridException>(() =>
                    client.Appearance.GetAttachmentResourcesAsync(token));
                Assert.Equal(GridErrorCode.CapabilityNotGranted, error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
