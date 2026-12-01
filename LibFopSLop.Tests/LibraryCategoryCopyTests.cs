using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task LibraryCategoryCopyUsesCopyMethodDestinationHeaderAndDepth()
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri>
            {
                ["LibraryAPIv3"] = new("https://example.invalid/library"),
            });
            var source = new Guid("aaaa0000-0000-0000-0000-000000000001");
            var destination = new Guid("aaaa0000-0000-0000-0000-000000000002");
            var created = new Guid("aaaa0000-0000-0000-0000-000000000003");
            var requests = new List<(string Method, string Query, string? Destination)>();
            using var http = new GridHttp(new StubHttpHandler((request, _) =>
            {
                requests.Add((request.Method.Method, request.RequestUri!.Query,
                    request.Headers.TryGetValues("Destination", out var values) ? values.Single() : null));
                return Task.FromResult(GridFixture.Ok($"<llsd><map><key>category_id</key><uuid>{created:D}</uuid></map></llsd>"));
            }));

            Assert.Equal(created, await http.CopyLibraryCategoryAsync(grants, source, destination, copySubfolders: false, token));
            var single = Assert.Single(requests);
            Assert.Equal("COPY", single.Method);
            Assert.StartsWith("?tid=", single.Query);
            Assert.EndsWith(",depth=0", single.Query);
            Assert.Equal(destination.ToString("D"), single.Destination);

            requests.Clear();
            Assert.Equal(created, await http.CopyLibraryCategoryAsync(grants, source, destination, copySubfolders: true, token));
            var recursive = Assert.Single(requests);
            Assert.StartsWith("?tid=", recursive.Query);
            Assert.DoesNotContain(",depth=0", recursive.Query);
            Assert.Equal(destination.ToString("D"), recursive.Destination);
        }

        [Fact]
        public async Task LibraryCategoryCopyClientUsesTheLibraryCapability()
        {
            var token = TestContext.Current.CancellationToken;
            var source = new Guid("bbbb0000-0000-0000-0000-000000000001");
            var destination = new Guid("bbbb0000-0000-0000-0000-000000000002");
            var created = new Guid("bbbb0000-0000-0000-0000-000000000003");
            var copied = false;
            await WithInventoryManagementClientAsync((request, _) =>
            {
                Assert.Equal("COPY", request.Method.Method);
                Assert.Equal($"/library/category/{source:D}", request.RequestUri!.AbsolutePath);
                Assert.EndsWith(",depth=0", request.RequestUri.Query);
                Assert.Equal(destination.ToString("D"), request.Headers.GetValues("Destination").Single());
                copied = true;
                return Task.FromResult(GridFixture.Ok($"<llsd><map><key>category_id</key><uuid>{created:D}</uuid></map></llsd>"));
            }, async (client, ct) =>
            {
                Assert.Equal(created, await client.Inventory.CopyLibraryFolderAsync(source, destination, copySubfolders: false, ct));
                Assert.True(copied);
            });
        }

        [Fact]
        public async Task LibraryCategoryCopyWithoutTheGrantReportsCapabilityNotGranted()
        {
            var token = TestContext.Current.CancellationToken;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<GridException>(() => client.Inventory.CopyLibraryFolderAsync(
                    Guid.NewGuid(), Guid.NewGuid(), copySubfolders: true, token));
                Assert.Equal(GridErrorCode.CapabilityNotGranted, error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
