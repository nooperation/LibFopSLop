using System.Net.Http;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task InterestListModePostsOnlyChangesAndResetSendsDelete()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var requests = new List<(HttpMethod Method, string? Mode)>();
            grid.InterestListHandler = async (request, ct) =>
            {
                if (request.Method == HttpMethod.Post)
                {
                    Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType?.MediaType);
                    var map = XElement.Parse(await request.Content.ReadAsStringAsync(ct)).Element("map")!;
                    Assert.Equal("mode", map.Element("key")!.Value);
                    requests.Add((HttpMethod.Post, map.Element("string")!.Value));
                }
                else
                {
                    Assert.Equal(HttpMethod.Delete, request.Method);
                    Assert.Null(request.Content);
                    requests.Add((HttpMethod.Delete, null));
                }

                return GridFixture.Ok("<llsd><map/></llsd>");
            };

            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);

                // The viewer starts in "default" mode, so the first Default request is a no-op.
                await client.Objects.SetInterestListModeAsync(InterestListMode.Default, token);
                Assert.Empty(requests);

                await client.Objects.SetInterestListModeAsync(InterestListMode.Full360, token);
                Assert.Equal((HttpMethod.Post, (string?)"360"), Assert.Single(requests));

                await client.Objects.SetInterestListModeAsync(InterestListMode.Full360, token);
                Assert.Single(requests);

                await client.Objects.ResetInterestListAsync(token);
                Assert.Equal(2, requests.Count);
                Assert.Equal((HttpMethod.Delete, (string?)null), requests[1]);

                // resetInterestList does not clear the viewer's cached mode, so the same 360 request stays skipped.
                await client.Objects.SetInterestListModeAsync(InterestListMode.Full360, token);
                Assert.Equal(2, requests.Count);

                await client.Objects.SetInterestListModeAsync(InterestListMode.Default, token);
                Assert.Equal((HttpMethod.Post, (string?)"default"), requests[2]);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task InterestListWithoutTheCapabilityReportsCapabilityNotGranted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<GridException>(() =>
                    client.Objects.SetInterestListModeAsync(InterestListMode.Full360, token));
                Assert.Equal(GridErrorCode.CapabilityNotGranted, error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
