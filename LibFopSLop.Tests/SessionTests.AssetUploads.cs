using System.Buffers.Binary;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        private const string TextureFixture = "AAAADGpQICANCocKAAAAFGZ0eXBqcDIgAAAAAGpwMiAAAAAtanAyaAAAABZpaGRyAAAAIAAAACAAAwgHAAAAAAAPY29scgEAAAAAABAAAAC7anAyY/9P/1EALwAAAAAAIAAAACAAAAAAAAAAAAAAAQAAAAEAAAAAAAAAAAAAAwcBAQcBAQcBAf9SAAwAAAABAAYCAgAA/1wAKSJ/IH7gfuB+oHbwdvB2wG8AbwBu4GdQZ1BnaFAFUAVQR1fTV9NXYv9kABEAAUxhdmM2MS4xOS4xMDD/kAAKAAAAAAAyAAH/k8/8AAwF6H/D+QMFhL/D+QIAdAAAAAAAAAAAAAAAAAAAAAAAAP/Z";
        private const string BenefitsDocument = """
            <llsd><map>
                <key>texture_upload_cost</key><integer>10</integer>
                <key>sound_upload_cost</key><integer>20</integer>
                <key>animation_upload_cost</key><integer>30</integer>
                <key>large_texture_upload_cost</key><array><integer>60</integer><integer>50</integer></array>
                <key>attachment_limit</key><integer>38</integer>
                <key>group_membership_limit</key><integer>42</integer>
                <key>picks_limit</key><integer>10</integer>
                <key>create_group_cost</key><integer>100</integer>
            </map></llsd>
            """;

        [Fact]
        public async Task TextureUploadUsesBothStagesAndConfirmsTheCreatedInventoryItem()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot", benefits: TestBenefits());
            var image = Convert.FromBase64String(TextureFixture);
            var folderId = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
            var itemId = Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444");
            var assetId = Guid.Parse("cccccccc-1111-2222-3333-444444444444");
            var issued = 0;
            var uploads = 0;
            grid.AssetUploadHandler = async (request, ct) =>
            {
                if (request.RequestUri!.AbsolutePath == "/asset-upload")
                {
                    Assert.Equal(HttpMethod.Post, request.Method);
                    Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType?.MediaType);
                    var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content.ReadAsStringAsync(ct))));
                    Assert.Equal(folderId, Assert.IsType<LlsdXml.Scalar<Guid>>(body.Entries["folder_id"]).Data);
                    Assert.Equal("texture", Assert.IsType<LlsdXml.Scalar<string>>(body.Entries["asset_type"]).Data);
                    Assert.Equal("texture", Assert.IsType<LlsdXml.Scalar<string>>(body.Entries["inventory_type"]).Data);
                    Assert.Equal("Fixture texture", Assert.IsType<LlsdXml.Scalar<string>>(body.Entries["name"]).Data);
                    Assert.Equal("Uploaded by tests", Assert.IsType<LlsdXml.Scalar<string>>(body.Entries["description"]).Data);
                    Assert.Equal(0, Assert.IsType<LlsdXml.Scalar<int>>(body.Entries["everyone_mask"]).Data);
                    Assert.Equal(0, Assert.IsType<LlsdXml.Scalar<int>>(body.Entries["group_mask"]).Data);
                    Assert.Equal(0x00082000, Assert.IsType<LlsdXml.Scalar<int>>(body.Entries["next_owner_mask"]).Data);
                    Assert.Equal(10, Assert.IsType<LlsdXml.Scalar<int>>(body.Entries["expected_upload_cost"]).Data);
                    issued++;
                    return GridFixture.Ok($"<llsd><map><key>uploader</key><string>https://example.invalid/asset-upload-binary?attempt={issued}</string></map></llsd>");
                }

                Assert.Equal("/asset-upload-binary", request.RequestUri.AbsolutePath);
                Assert.Equal("application/octet-stream", request.Content!.Headers.ContentType?.MediaType);
                Assert.Equal(image, await request.Content.ReadAsByteArrayAsync(ct));
                uploads++;
                return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_inventory_item</key><uuid>{itemId:D}</uuid><key>new_asset</key><uuid>{assetId:D}</uuid><key>upload_price</key><integer>10</integer></map></llsd>");
            };
            grid.InventoryHandler = (request, ct) =>
            {
                Assert.Equal($"/inventory/item/{itemId:D}", request.RequestUri!.AbsolutePath);
                return Task.FromResult(GridFixture.Ok($"""
                    <llsd><map><key>item_id</key><uuid>{itemId:D}</uuid><key>parent_id</key><uuid>{folderId:D}</uuid>
                    <key>type</key><string>texture</string><key>name</key><string>Fixture texture</string>
                    <key>desc</key><string>Uploaded by tests</string><key>asset_id</key><uuid>{assetId:D}</uuid></map></llsd>
                    """));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await SetObservedBalanceAsync(grid, client, 500, token);
                var uploaded = await client.Uploads.UploadTextureAsync(image, "Fixture texture", "Uploaded by tests", folderId, token);
                Assert.Equal(1, issued);
                Assert.Equal(1, uploads);
                Assert.Equal(itemId, uploaded.ItemId);
                Assert.Equal(assetId, uploaded.AssetId);
                Assert.Equal(10, uploaded.UploadPrice);
                Assert.Equal("Fixture texture", uploaded.Item.Item.Name);
                Assert.Equal(assetId, uploaded.Item.AssetId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LargeTextureUsesThePublishedLargeUploadPrice()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot", benefits: TestBenefits());
            var folderId = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
            var itemId = Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444");
            var assetId = Guid.Parse("cccccccc-1111-2222-3333-444444444444");
            var expectedCost = 0;
            grid.AssetUploadHandler = async (request, ct) =>
            {
                if (request.RequestUri!.AbsolutePath == "/asset-upload")
                {
                    var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                    expectedCost = Assert.IsType<LlsdXml.Scalar<int>>(body.Entries["expected_upload_cost"]).Data;
                    return GridFixture.Ok("<llsd><map><key>uploader</key><string>https://example.invalid/asset-upload-binary</string></map></llsd>");
                }

                await request.Content!.ReadAsByteArrayAsync(ct);
                return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_inventory_item</key><uuid>{itemId:D}</uuid><key>new_asset</key><uuid>{assetId:D}</uuid><key>upload_price</key><integer>50</integer></map></llsd>");
            };
            grid.InventoryHandler = (request, ct) => Task.FromResult(GridFixture.Ok($"""
                <llsd><map><key>item_id</key><uuid>{itemId:D}</uuid><key>parent_id</key><uuid>{folderId:D}</uuid>
                <key>type</key><string>texture</string><key>name</key><string>Large</string>
                <key>desc</key><string></string><key>asset_id</key><uuid>{assetId:D}</uuid></map></llsd>
                """));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await SetObservedBalanceAsync(grid, client, 500, token);
                var uploaded = await client.Uploads.UploadTextureAsync(LargeCodestream(2048, 2048), "Large", string.Empty, folderId, token);
                Assert.Equal(50, expectedCost);
                Assert.Equal(50, uploaded.UploadPrice);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AssetUploadRejectsTheUploadWhenTheBalanceIsTooLow()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot", benefits: TestBenefits());
            var issued = 0;
            grid.AssetUploadHandler = (request, ct) =>
            {
                issued++;
                return Task.FromResult(GridFixture.Ok("<llsd><map><key>uploader</key><string>https://example.invalid/asset-upload-binary</string></map></llsd>"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await SetObservedBalanceAsync(grid, client, 5, token);
                var error = await Assert.ThrowsAsync<AssetUploadException>(() => client.Uploads.UploadTextureAsync(
                    Convert.FromBase64String(TextureFixture), "Too expensive", string.Empty, Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444"), token));
                Assert.Equal("InsufficientFunds", error.Code);
                Assert.Equal("required=10; available=5", error.Detail);
                Assert.Equal(0, issued);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task RejectedAssetUploadRequestsAFreshUploader()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot", benefits: TestBenefits());
            var folderId = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
            var itemId = Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444");
            var assetId = Guid.Parse("cccccccc-1111-2222-3333-444444444444");
            var issued = 0;
            var uploads = 0;
            grid.AssetUploadHandler = async (request, ct) =>
            {
                if (request.RequestUri!.AbsolutePath == "/asset-upload")
                {
                    issued++;
                    return GridFixture.Ok($"<llsd><map><key>uploader</key><string>https://example.invalid/asset-upload-binary?attempt={issued}</string></map></llsd>");
                }

                uploads++;
                await request.Content!.ReadAsByteArrayAsync(ct);
                return uploads == 1
                    ? GridFixture.Ok("<llsd><map><key>state</key><string>failed</string><key>message</key><string>unsupported codec</string></map></llsd>")
                    : GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_inventory_item</key><uuid>{itemId:D}</uuid><key>new_asset</key><uuid>{assetId:D}</uuid></map></llsd>");
            };
            grid.InventoryHandler = (request, ct) => Task.FromResult(GridFixture.Ok($"""
                <llsd><map><key>item_id</key><uuid>{itemId:D}</uuid><key>parent_id</key><uuid>{folderId:D}</uuid>
                <key>type</key><string>texture</string><key>name</key><string>Retry</string>
                <key>desc</key><string></string><key>asset_id</key><uuid>{assetId:D}</uuid></map></llsd>
                """));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await SetObservedBalanceAsync(grid, client, 500, token);
                var uploading = client.Uploads.UploadTextureAsync(Convert.FromBase64String(TextureFixture), "Retry", string.Empty, folderId, token);
                await AdvanceDelayAsync(grid, token, TimeSpan.FromSeconds(1));
                var uploaded = await uploading;
                Assert.Equal(2, issued);
                Assert.Equal(2, uploads);
                Assert.Equal(itemId, uploaded.ItemId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AssetUploadFailsWithoutTheCapabilityOrWithAMismatchedReadback()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var image = Convert.FromBase64String(TextureFixture);
            var folderId = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await SetObservedBalanceAsync(grid, client, 500, token);
                var missing = await Assert.ThrowsAsync<AssetUploadException>(() => client.Uploads.UploadTextureAsync(image, "Missing", string.Empty, folderId, token));
                Assert.Equal("AssetUploadCapabilityNotGranted", missing.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AssetUploadReadbackMustMatchTheReportedItemAndAsset()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var image = Convert.FromBase64String(TextureFixture);
            var folderId = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
            var itemId = Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444");
            var assetId = Guid.Parse("cccccccc-1111-2222-3333-444444444444");
            grid.AssetUploadHandler = async (request, ct) =>
            {
                if (request.RequestUri!.AbsolutePath == "/asset-upload")
                {
                    return GridFixture.Ok("<llsd><map><key>uploader</key><string>https://example.invalid/asset-upload-binary</string></map></llsd>");
                }

                await request.Content!.ReadAsByteArrayAsync(ct);
                return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_inventory_item</key><uuid>{itemId:D}</uuid><key>new_asset</key><uuid>{assetId:D}</uuid></map></llsd>");
            };
            grid.InventoryHandler = (request, ct) => Task.FromResult(GridFixture.Ok($"""
                <llsd><map><key>item_id</key><uuid>{itemId:D}</uuid><key>parent_id</key><uuid>{folderId:D}</uuid>
                <key>type</key><string>texture</string><key>name</key><string>Different name</string>
                <key>desc</key><string></string><key>asset_id</key><uuid>{assetId:D}</uuid></map></llsd>
                """));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await SetObservedBalanceAsync(grid, client, 500, token);
                var error = await Assert.ThrowsAsync<AssetUploadException>(() => client.Uploads.UploadTextureAsync(image, "Mismatch", string.Empty, folderId, token));
                Assert.Equal("AssetUploadReadbackMismatch", error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AssetUploadRejectsEmptyAndUndecodablePayloadsBeforeAnyRequest()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot", benefits: TestBenefits());
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var folderId = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
                var empty = await Assert.ThrowsAsync<AssetUploadException>(() => client.Uploads.UploadTextureAsync(ReadOnlyMemory<byte>.Empty, "Empty", string.Empty, folderId, token));
                Assert.Equal("AssetUploadEmpty", empty.Code);
                var invalid = await Assert.ThrowsAsync<AssetUploadException>(() => client.Uploads.UploadTextureAsync(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }, "Bad", string.Empty, folderId, token));
                Assert.Equal("AssetUploadNotJpeg2000", invalid.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void Jpeg2000DimensionsAreReadFromContainersAndCodestreams()
        {
            Assert.True(Jpeg2000Image.TryReadDimensions(Convert.FromBase64String(TextureFixture), out var width, out var height));
            Assert.Equal(32, width);
            Assert.Equal(32, height);
            var codestream = LargeCodestream(2048, 1536);
            Assert.True(Jpeg2000Image.TryReadDimensions(codestream, out width, out height));
            Assert.Equal(2048, width);
            Assert.Equal(1536, height);
            Assert.False(Jpeg2000Image.TryReadDimensions(new byte[16], out _, out _));
        }

        [Fact]
        public void ViewerBenefitsDocumentKeepsMissingValuesUnknownAndSortsLargeCosts()
        {
            var benefits = ViewerBenefits.Read(LlsdXml.Read(XDocument.Parse(BenefitsDocument)));
            Assert.Equal(10, benefits.TextureUploadCost);
            Assert.Equal(20, benefits.SoundUploadCost);
            Assert.Equal(30, benefits.AnimationUploadCost);
            Assert.Equal(new[] { 50, 60 }, benefits.LargeTextureUploadCosts);
            Assert.Equal(38, benefits.AttachmentLimit);
            Assert.Equal(100, benefits.CreateGroupCost);
            Assert.Null(benefits.AnimatedObjectLimit);

            var sparse = ViewerBenefits.Read(LlsdXml.Read(XDocument.Parse("<llsd><map><key>texture_upload_cost</key><integer>7</integer></map></llsd>")));
            Assert.Equal(7, sparse.TextureUploadCost);
            Assert.Null(sparse.SoundUploadCost);
            Assert.Equal(new[] { 7 }, sparse.LargeTextureUploadCosts);
        }

        private static ViewerBenefits TestBenefits()
        {
            return ViewerBenefits.Read(LlsdXml.Read(XDocument.Parse(BenefitsDocument)));
        }

        private static async Task SetObservedBalanceAsync(NameGrid grid, SecondLifeClient client, int amount, CancellationToken token)
        {
            using var balances = client.Subscribe<MoneyBalanceUpdatedEvent>();
            await using var reader = balances.ReadAllAsync(token).GetAsyncEnumerator(token);
            grid.Simulator.Send(MessageId.MoneyBalanceReply, 1000, MoneyReplyBody(GridFixture.Agent, Guid.Empty, amount));
            await ExpectEventAsync<MoneyBalanceUpdatedEvent>(reader, _ => true);
        }

        private static byte[] LargeCodestream(int width, int height)
        {
            // A codestream header with the SIZ marker; only the dimensions matter for pricing checks.
            var payload = new byte[64];
            payload[0] = 0xFF;
            payload[1] = 0x4F;
            payload[2] = 0xFF;
            payload[3] = 0x51;
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(4), 41);
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(8), (uint)width);
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(12), (uint)height);
            return payload;
        }
    }
}
