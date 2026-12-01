using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class ViewerAssetTests
    {
        [Fact]
        public async Task ViewerAssetDownloadUsesTheViewerQueryNamesAndReturnsRawBytes()
        {
            var token = TestContext.Current.CancellationToken;
            var assetId = new Guid("aaaa1111-2222-3333-4444-555566667777");
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["ViewerAsset"] = new("https://example.invalid/asset") });
            using var http = new GridHttp(new StubHttpHandler((request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/asset/", request.RequestUri!.AbsolutePath);
                Assert.Equal("?notecard_id=" + assetId.ToString("D"), request.RequestUri.Query);
                return Task.FromResult(GridFixture.Ok("note text"));
            }));

            var bytes = await http.GetViewerAssetAsync(grants, ViewerAssetType.Notecard, assetId, token);
            Assert.Equal("note text"u8.ToArray(), bytes);
            Assert.Equal("animatn", GridHttp.ViewerAssetTypeName(ViewerAssetType.Animation));
            Assert.Equal("script", GridHttp.ViewerAssetTypeName(ViewerAssetType.Script));
            Assert.Equal("callcard", GridHttp.ViewerAssetTypeName(ViewerAssetType.CallingCard));
            Assert.Equal("mesh", GridHttp.ViewerAssetTypeName(ViewerAssetType.Mesh));
            Assert.Equal("gltf", GridHttp.ViewerAssetTypeName(ViewerAssetType.Gltf));
            Assert.Equal("glbin", GridHttp.ViewerAssetTypeName(ViewerAssetType.GltfBinary));
            Assert.Equal("lsltext", GridHttp.ViewerAssetTypeName(ViewerAssetType.ScriptText));
            Assert.Equal("lslbyte", GridHttp.ViewerAssetTypeName(ViewerAssetType.ScriptBytecode));
            Assert.Equal("snd_wav", GridHttp.ViewerAssetTypeName(ViewerAssetType.SoundWav));
            Assert.Equal("img_tga", GridHttp.ViewerAssetTypeName(ViewerAssetType.ImageTga));
            Assert.Equal("jpeg", GridHttp.ViewerAssetTypeName(ViewerAssetType.ImageJpeg));
            Assert.Equal("txtr_tga", GridHttp.ViewerAssetTypeName(ViewerAssetType.TextureTga));
            Assert.Equal("link_f", GridHttp.ViewerAssetTypeName(ViewerAssetType.LinkFolder));
            Assert.Equal("simstate", GridHttp.ViewerAssetTypeName(ViewerAssetType.SimState));
        }

        [Fact]
        public async Task ViewerAssetDownloadRequiresTheGrantAndANonEmptyBody()
        {
            var token = TestContext.Current.CancellationToken;
            var assetId = Guid.NewGuid();
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["ViewerAsset"] = new("https://example.invalid/asset") });
            using var empty = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok(string.Empty))));
            var missing = await Assert.ThrowsAsync<GridException>(() => empty.GetViewerAssetAsync(grants, ViewerAssetType.Texture, assetId, token));
            Assert.Equal(GridErrorCode.InvalidCapabilityResponse, missing.Code);

            using var ungranted = new GridHttp(new StubHttpHandler((_, _) => throw new Xunit.Sdk.XunitException("No request expected")));
            var error = await Assert.ThrowsAsync<GridException>(() =>
                ungranted.GetViewerAssetAsync(new RegionCapabilities(new Dictionary<string, Uri>()), ViewerAssetType.Texture, assetId, token));
            Assert.Equal(GridErrorCode.CapabilityNotGranted, error.Code);
        }
    }
}
