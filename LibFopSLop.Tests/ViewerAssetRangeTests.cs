using System.Net;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class ViewerAssetRangeTests
    {
        private static readonly Guid TextureId = new("89556747-24cb-43ed-920b-47caed15465f");

        [Fact]
        public async Task RangeResponseCarriesTheServedWindowAndAsksForTheRightBytes()
        {
            var token = TestContext.Current.CancellationToken;
            string? rangeHeader = null;
            string? requestUri = null;
            using var grid = new GridHttp(new StubHttpHandler((request, _) =>
            {
                rangeHeader = request.Headers.Range?.ToString();
                requestUri = request.RequestUri?.ToString();
                var content = new ByteArrayContent(new byte[600]);
                content.Headers.TryAddWithoutValidation("Content-Range", "bytes 0-599/98282");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
            }));
            var grants = new RegionCapabilities(new Dictionary<string, Uri>
            {
                ["ViewerAsset"] = new("https://example.invalid/asset"),
            });

            var result = await grid.GetViewerAssetRangeAsync(
                grants, ViewerAssetType.Texture, TextureId, 0, 600, token);

            Assert.Equal("bytes=0-599", rangeHeader);
            Assert.Contains("texture_id=" + TextureId, requestUri);
            Assert.True(result.Partial);
            Assert.Equal(0, result.Offset);
            Assert.Equal(600L, result.Length);
            Assert.Equal(98282L, result.TotalLength);
            Assert.Equal(600L, result.EndExclusive);
            Assert.False(result.Complete);
        }

        [Fact]
        public async Task PartialResponseWithoutContentRangeStaysUsable()
        {
            var token = TestContext.Current.CancellationToken;
            using var grid = new GridHttp(new StubHttpHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent(new byte[600]),
                })));
            var grants = new RegionCapabilities(new Dictionary<string, Uri>
            {
                ["ViewerAsset"] = new("https://example.invalid/asset"),
            });

            var result = await grid.GetViewerAssetRangeAsync(
                grants, ViewerAssetType.Texture, TextureId, 0, 600, token);

            Assert.True(result.Partial);
            Assert.Null(result.Offset);
            Assert.Null(result.Length);
            Assert.Null(result.TotalLength);
            Assert.False(result.Complete);
        }

        [Fact]
        public async Task WholeAssetResponseIsMarkedComplete()
        {
            var token = TestContext.Current.CancellationToken;
            using var grid = new GridHttp(new StubHttpHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(new byte[98282]),
                })));
            var grants = new RegionCapabilities(new Dictionary<string, Uri>
            {
                ["ViewerAsset"] = new("https://example.invalid/asset"),
            });

            var result = await grid.GetViewerAssetRangeAsync(
                grants, ViewerAssetType.Texture, TextureId, 0, 600, token);

            Assert.False(result.Partial);
            Assert.True(result.Complete);
            Assert.Null(result.Offset);
        }

        [Theory]
        [InlineData("bytes 0-599/98282", 0L, 600L, 98282L)]
        [InlineData("bytes 49141-57344/98282", 49141L, 8204L, 98282L)]
        [InlineData("BYTES 10-19/*", 10L, 10L, null)]
        [InlineData("garbage", null, null, null)]
        [InlineData("bytes 20-10/100", null, null, null)]
        public void ContentRangeParsingHandlesRfcFormsAndGarbage(
            string header, long? expectedOffset, long? expectedLength, long? expectedTotal)
        {
            var range = ViewerAssetRange.FromResponse([1, 2, 3], partial: true, contentRange: header);

            Assert.Equal(expectedOffset, range.Offset);
            if (expectedOffset is null)
            {
                Assert.Equal(3, range.Bytes.Length);
                Assert.Null(range.Length);
                Assert.Null(range.TotalLength);
                return;
            }

            Assert.Equal(expectedLength, range.Length);
            Assert.Equal(expectedTotal, range.TotalLength);
        }
    }
}
