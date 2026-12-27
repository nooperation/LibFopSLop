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

        /// <summary>The grid answers "Invalid asset type: animation" to any other name; its words reach the caller.</summary>
        [Fact]
        public async Task AnimationUploadNamesTheAssetTypeAsTheGridDoesAndPassesARefusalOn()
        {
            using var deadline = Watchdog();
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot", benefits: TestBenefits());
            var posts = 0;
            grid.AssetUploadHandler = async (request, ct) =>
            {
                Assert.Equal("/asset-upload", request.RequestUri!.AbsolutePath);
                var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                Assert.Equal("animatn", Assert.IsType<LlsdXml.Scalar<string>>(body.Entries["asset_type"]).Data);
                Assert.Equal("animation", Assert.IsType<LlsdXml.Scalar<string>>(body.Entries["inventory_type"]).Data);
                posts++;
                return GridFixture.Ok("<llsd><map><key>error</key><map><key>message</key><string>Not today.</string></map><key>state</key><string>error</string></map></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, deadline.Token);
                await SetObservedBalanceAsync(grid, client, 500, deadline.Token);
                var refusal = await Assert.ThrowsAsync<AssetUploadException>(() =>
                    client.Uploads.UploadAnimationAsync(new byte[] { 1, 0, 0, 0 }, "Walk", folderId: Guid.NewGuid(), cancellationToken: deadline.Token));
                Assert.Equal("AssetUploadRefused", refusal.Code);
                Assert.Equal("Not today.", refusal.Detail);
                Assert.Equal(1, posts);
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
                <key>desc</key><string>(No Description)</string><key>asset_id</key><uuid>{assetId:D}</uuid></map></llsd>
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
                <key>desc</key><string>(No Description)</string><key>asset_id</key><uuid>{assetId:D}</uuid></map></llsd>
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

        [Fact]
        public async Task TextureUploadFallsBackToTheLegacyAssetSystemWhenTheCapabilityIsMissing()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var folderId = s_managementFolder;
            var itemId = s_managementSpecial;
            var assetId = Guid.Empty;
            grid.InventoryHandler = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
            {
                var path when path == $"/inventory/category/{folderId:D}/children" => GridFixture.Ok($"""
                    <llsd><map><key>category_id</key><uuid>{folderId:D}</uuid><key>parent_id</key><uuid>{Guid.Empty:D}</uuid>
                    <key>name</key><string>Root</string><key>type_default</key><integer>8</integer><key>version</key><integer>1</integer>
                    <key>_embedded</key><map><key>categories</key><map/><key>items</key><map/><key>links</key><map/></map></map></llsd>
                    """),
                var path when path == $"/inventory/item/{itemId:D}" => GridFixture.Ok($"""
                    <llsd><map><key>item_id</key><uuid>{itemId:D}</uuid><key>parent_id</key><uuid>{folderId:D}</uuid>
                    <key>name</key><string>Legacy texture</string><key>desc</key><string>Legacy description</string>
                    <key>type</key><string>texture</string><key>inv_type</key><string>texture</string>
                    <key>asset_id</key><uuid>{assetId:D}</uuid><key>flags</key><integer>0</integer>
                    <key>permissions</key><map><key>owner_id</key><uuid>{GridFixture.Agent:D}</uuid>
                    <key>group_mask</key><integer>0</integer><key>everyone_mask</key><integer>0</integer>
                    <key>next_owner_mask</key><integer>532480</integer></map></map></llsd>
                    """),
                _ => throw new InvalidOperationException("Unexpected inventory request " + request.RequestUri),
            });
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var image = Convert.FromBase64String(TextureFixture);
                var uploading = client.Uploads.UploadTextureAsync(image, "Legacy texture", "Legacy description", folderId, token);

                var request = await grid.Simulator.ExpectAsync(MessageId.AssetUploadRequest, token);
                var transactionId = new Guid(request.Body.AsSpan(0, 16), bigEndian: true);
                Assert.Equal(0, request.Body[16]);
                Assert.Equal(0, request.Body[17]);
                Assert.Equal(0, request.Body[18]);
                var inlineLength = BinaryPrimitives.ReadUInt16LittleEndian(request.Body.AsSpan(19));
                Assert.Equal(image.Length, inlineLength);
                Assert.Equal(image, request.Body.AsSpan(21, inlineLength).ToArray());

                assetId = LegacyAssetId(transactionId, GridFixture.SecureSession);
                grid.Simulator.Send(MessageId.AssetUploadComplete, 110, AssetUploadCompleteBody(assetId, 0, true), PacketFlags.Reliable);

                var create = await grid.Simulator.ExpectAsync(MessageId.CreateInventoryItem, token);
                Assert.Equal(transactionId, new Guid(create.Body.AsSpan(52, 16), bigEndian: true));
                Assert.Equal(new byte[] { 0, 0, 0 }, create.Body.AsSpan(72, 3).ToArray());
                var callback = BinaryPrimitives.ReadUInt32LittleEndian(create.Body.AsSpan(32));
                grid.Simulator.Ack(112, create.Sequence);
                grid.Simulator.Send(MessageId.UpdateCreateInventoryItem, 113, InventoryCopyCallback(callback, false));

                var uploaded = await uploading.WaitAsync(token);
                Assert.Equal((itemId, assetId, 0), (uploaded.ItemId, uploaded.AssetId, uploaded.UploadPrice));
                Assert.Equal("Legacy texture", uploaded.Item.Item.Name);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LargeLegacyUploadServesTheAssetToARequestXferAndCompletes()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var folderId = s_managementFolder;
            var itemId = s_managementSpecial;
            var assetId = Guid.Empty;
            grid.InventoryHandler = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
            {
                var path when path == $"/inventory/category/{folderId:D}/children" => GridFixture.Ok($"""
                    <llsd><map><key>category_id</key><uuid>{folderId:D}</uuid><key>parent_id</key><uuid>{Guid.Empty:D}</uuid>
                    <key>name</key><string>Root</string><key>type_default</key><integer>8</integer><key>version</key><integer>1</integer>
                    <key>_embedded</key><map><key>categories</key><map/><key>items</key><map/><key>links</key><map/></map></map></llsd>
                    """),
                var path when path == $"/inventory/item/{itemId:D}" => GridFixture.Ok($"""
                    <llsd><map><key>item_id</key><uuid>{itemId:D}</uuid><key>parent_id</key><uuid>{folderId:D}</uuid>
                    <key>name</key><string>Large texture</string><key>desc</key><string>(No Description)</string>
                    <key>type</key><string>texture</string><key>inv_type</key><string>texture</string>
                    <key>asset_id</key><uuid>{assetId:D}</uuid><key>flags</key><integer>0</integer>
                    <key>permissions</key><map><key>owner_id</key><uuid>{GridFixture.Agent:D}</uuid></map></map></llsd>
                    """),
                _ => throw new InvalidOperationException("Unexpected inventory request " + request.RequestUri),
            });
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var image = new byte[2000];
                LargeCodestream(2048, 2048).CopyTo(image, 0);
                var uploading = client.Uploads.UploadTextureAsync(image, "Large texture", string.Empty, folderId, token);

                var request = await grid.Simulator.ExpectAsync(MessageId.AssetUploadRequest, token);
                var transactionId = new Guid(request.Body.AsSpan(0, 16), bigEndian: true);
                Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(request.Body.AsSpan(19)));
                assetId = LegacyAssetId(transactionId, GridFixture.SecureSession);

                var xferId = 0x1234_5678_9ABC_DEF0UL;
                grid.Simulator.Send(MessageId.RequestXfer, 120,
                    RequestXferBody(xferId, string.Empty, XferPath.None, useBigPackets: false, vFileId: assetId, vFileType: 0));
                var received = new MemoryStream();
                var sequence = 121u;
                while (true)
                {
                    var packet = await grid.Simulator.ExpectAsync(MessageId.SendXferPacket, token);
                    var offset = sizeof(ulong) + sizeof(uint);
                    var length = BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(offset));
                    var data = packet.Body.AsSpan(offset + sizeof(ushort), length).ToArray();
                    var number = BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(sizeof(ulong)));
                    Assert.Equal(xferId, BinaryPrimitives.ReadUInt64LittleEndian(packet.Body));
                    if (SimMessages.XferPacketNumber(number) == 0)
                    {
                        Assert.Equal(image.Length, BinaryPrimitives.ReadInt32LittleEndian(data));
                        received.Write(data, sizeof(int), data.Length - sizeof(int));
                    }
                    else
                    {
                        received.Write(data);
                    }

                    grid.Simulator.Send(MessageId.ConfirmXferPacket, sequence++, SimMessages.ConfirmXferPacket(xferId, SimMessages.XferPacketNumber(number)));
                    if (SimMessages.IsLastXferPacket(number) == true)
                    {
                        break;
                    }
                }

                Assert.Equal(image, received.ToArray());
                grid.Simulator.Send(MessageId.AssetUploadComplete, sequence++, AssetUploadCompleteBody(assetId, 0, true), PacketFlags.Reliable);

                var create = await grid.Simulator.ExpectAsync(MessageId.CreateInventoryItem, token);
                var callback = BinaryPrimitives.ReadUInt32LittleEndian(create.Body.AsSpan(32));
                grid.Simulator.Ack(sequence++, create.Sequence);
                grid.Simulator.Send(MessageId.UpdateCreateInventoryItem, sequence++, InventoryCopyCallback(callback, false));
                var uploaded = await uploading.WaitAsync(token);
                Assert.Equal(assetId, uploaded.AssetId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LegacyUploadFailureDoesNotCreateAnInventoryItem()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var folderId = s_managementFolder;
            grid.InventoryHandler = (request, _) => Task.FromResult(GridFixture.Ok($"""
                <llsd><map><key>category_id</key><uuid>{folderId:D}</uuid><key>parent_id</key><uuid>{Guid.Empty:D}</uuid>
                <key>name</key><string>Root</string><key>type_default</key><integer>8</integer><key>version</key><integer>1</integer>
                <key>_embedded</key><map><key>categories</key><map/><key>items</key><map/><key>links</key><map/></map></map></llsd>
                """));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var uploading = client.Uploads.UploadTextureAsync(Convert.FromBase64String(TextureFixture), "Rejected", string.Empty, folderId, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.AssetUploadRequest, token);
                var transactionId = new Guid(request.Body.AsSpan(0, 16), bigEndian: true);
                var assetId = LegacyAssetId(transactionId, GridFixture.SecureSession);
                grid.Simulator.Send(MessageId.AssetUploadComplete, 130, AssetUploadCompleteBody(assetId, 0, false), PacketFlags.Reliable);
                var error = await Assert.ThrowsAsync<AssetUploadException>(() => uploading);
                Assert.Equal("LegacyAssetUploadRejected", error.Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.CreateInventoryItem, TimeSpan.FromMilliseconds(200), token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SnapshotUploadUsesTheSnapshotInventoryTypeFolderAndDefaults()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot", benefits: TestBenefits());
            var image = Convert.FromBase64String(TextureFixture);
            var snapshotFolder = Guid.Parse("dddddddd-1111-2222-3333-444444444444");
            var itemId = Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444");
            var assetId = Guid.Parse("cccccccc-1111-2222-3333-444444444444");
            var issued = 0;
            var uploads = 0;
            grid.AssetUploadHandler = async (request, ct) =>
            {
                if (request.RequestUri!.AbsolutePath == "/asset-upload")
                {
                    var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                    Assert.Equal(snapshotFolder, Assert.IsType<LlsdXml.Scalar<Guid>>(body.Entries["folder_id"]).Data);
                    Assert.Equal("texture", Assert.IsType<LlsdXml.Scalar<string>>(body.Entries["asset_type"]).Data);
                    Assert.Equal("snapshot", Assert.IsType<LlsdXml.Scalar<string>>(body.Entries["inventory_type"]).Data);
                    Assert.Equal("(No Name)", Assert.IsType<LlsdXml.Scalar<string>>(body.Entries["name"]).Data);
                    Assert.Equal("(No Description)", Assert.IsType<LlsdXml.Scalar<string>>(body.Entries["description"]).Data);
                    Assert.Equal(0x7FFFFFFF, Assert.IsType<LlsdXml.Scalar<int>>(body.Entries["next_owner_mask"]).Data);
                    Assert.Equal(0, Assert.IsType<LlsdXml.Scalar<int>>(body.Entries["group_mask"]).Data);
                    Assert.Equal(0, Assert.IsType<LlsdXml.Scalar<int>>(body.Entries["everyone_mask"]).Data);
                    Assert.Equal(10, Assert.IsType<LlsdXml.Scalar<int>>(body.Entries["expected_upload_cost"]).Data);
                    issued++;
                    return GridFixture.Ok("<llsd><map><key>uploader</key><string>https://example.invalid/asset-upload-binary</string></map></llsd>");
                }

                uploads++;
                Assert.Equal(image, await request.Content!.ReadAsByteArrayAsync(ct));
                return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_inventory_item</key><uuid>{itemId:D}</uuid><key>new_asset</key><uuid>{assetId:D}</uuid><key>upload_price</key><integer>10</integer></map></llsd>");
            };
            grid.InventoryHandler = (request, ct) => Task.FromResult(GridFixture.Ok($"""
                <llsd><map><key>item_id</key><uuid>{itemId:D}</uuid><key>parent_id</key><uuid>{snapshotFolder:D}</uuid>
                <key>type</key><string>texture</string><key>inv_type</key><string>snapshot</string>
                <key>name</key><string>(No Name)</string><key>desc</key><string>(No Description)</string>
                <key>asset_id</key><uuid>{assetId:D}</uuid>
                <key>permissions</key><map><key>next_owner_mask</key><integer>2147483647</integer></map></map></llsd>
                """));
            var login = new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode,
                GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
            {
                SecureSession = GridFixture.SecureSession,
                Inventory = new LoginInventory(s_managementRoot,
                    [new LoginInventoryFolder(snapshotFolder, s_managementRoot, "Snapshots", 15, 1)]),
                Benefits = TestBenefits(),
            };
            await using var client = grid.CreateClient(enableDisplayNames: false, login: login);
            try
            {
                await grid.ConnectAsync(client, token);
                await SetObservedBalanceAsync(grid, client, 500, token);
                var uploaded = await client.Uploads.UploadSnapshotAsync(image, cancellationToken: token);
                Assert.Equal(1, issued);
                Assert.Equal(1, uploads);
                Assert.Equal((itemId, assetId, 10), (uploaded.ItemId, uploaded.AssetId, uploaded.UploadPrice));
                Assert.Equal(15, uploaded.Item.Item.InventoryType);
                Assert.Equal("(No Name)", uploaded.Item.Item.Name);
                Assert.Equal("(No Description)", uploaded.Item.Item.Description);
                Assert.Equal(0x7FFFFFFFu, uploaded.Item.NextOwnerMask);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SnapshotUploadStripsNonprintableText()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot", benefits: TestBenefits());
            var image = Convert.FromBase64String(TextureFixture);
            var snapshotFolder = Guid.Parse("dddddddd-1111-2222-3333-444444444444");
            var itemId = Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444");
            var assetId = Guid.Parse("cccccccc-1111-2222-3333-444444444444");
            grid.AssetUploadHandler = async (request, ct) =>
            {
                if (request.RequestUri!.AbsolutePath == "/asset-upload")
                {
                    var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                    Assert.Equal("Cafe Snapshot", Assert.IsType<LlsdXml.Scalar<string>>(body.Entries["name"]).Data);
                    Assert.Equal("Taken by The Tester", Assert.IsType<LlsdXml.Scalar<string>>(body.Entries["description"]).Data);
                    return GridFixture.Ok("<llsd><map><key>uploader</key><string>https://example.invalid/asset-upload-binary</string></map></llsd>");
                }

                await request.Content!.ReadAsByteArrayAsync(ct);
                return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_inventory_item</key><uuid>{itemId:D}</uuid><key>new_asset</key><uuid>{assetId:D}</uuid></map></llsd>");
            };
            grid.InventoryHandler = (request, ct) => Task.FromResult(GridFixture.Ok($"""
                <llsd><map><key>item_id</key><uuid>{itemId:D}</uuid><key>parent_id</key><uuid>{snapshotFolder:D}</uuid>
                <key>type</key><string>texture</string><key>inv_type</key><string>snapshot</string>
                <key>name</key><string>Cafe Snapshot</string><key>desc</key><string>Taken by The Tester</string>
                <key>asset_id</key><uuid>{assetId:D}</uuid></map></llsd>
                """));
            var login = new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode,
                GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
            {
                SecureSession = GridFixture.SecureSession,
                Inventory = new LoginInventory(s_managementRoot,
                    [new LoginInventoryFolder(snapshotFolder, s_managementRoot, "Snapshots", 15, 1)]),
                Benefits = TestBenefits(),
            };
            await using var client = grid.CreateClient(enableDisplayNames: false, login: login);
            try
            {
                await grid.ConnectAsync(client, token);
                await SetObservedBalanceAsync(grid, client, 500, token);
                var uploaded = await client.Uploads.UploadSnapshotAsync(image, "Café \u0001Snapshot",
                    "Taken\u0001 by The Tester", cancellationToken: token);
                Assert.Equal("Cafe Snapshot", uploaded.Item.Item.Name);
                Assert.Equal("Taken by The Tester", uploaded.Item.Item.Description);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SnapshotUploadFallsBackToTheLegacyAssetSystem()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var image = Convert.FromBase64String(TextureFixture);
            var snapshotFolder = s_managementFolder;
            var itemId = s_managementSpecial;
            var assetId = Guid.Empty;
            grid.InventoryHandler = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
            {
                var path when path == $"/inventory/category/{snapshotFolder:D}/children" => GridFixture.Ok($"""
                    <llsd><map><key>category_id</key><uuid>{snapshotFolder:D}</uuid><key>parent_id</key><uuid>{s_managementRoot:D}</uuid>
                    <key>name</key><string>Snapshots</string><key>type_default</key><integer>-1</integer><key>version</key><integer>1</integer>
                    <key>_embedded</key><map><key>categories</key><map/><key>items</key><map/><key>links</key><map/></map></map></llsd>
                    """),
                var path when path == $"/inventory/category/{s_managementRoot:D}/children" => GridFixture.Ok($"""
                    <llsd><map><key>category_id</key><uuid>{s_managementRoot:D}</uuid><key>parent_id</key><uuid>{Guid.Empty:D}</uuid>
                    <key>name</key><string>Root</string><key>type_default</key><integer>8</integer><key>version</key><integer>1</integer>
                    <key>_embedded</key><map><key>categories</key><map/><key>items</key><map/><key>links</key><map/></map></map></llsd>
                    """),
                var path when path == $"/inventory/item/{itemId:D}" => GridFixture.Ok($"""
                    <llsd><map><key>item_id</key><uuid>{itemId:D}</uuid><key>parent_id</key><uuid>{snapshotFolder:D}</uuid>
                    <key>name</key><string>(No Name)</string><key>desc</key><string>(No Description)</string>
                    <key>type</key><string>texture</string><key>inv_type</key><string>snapshot</string>
                    <key>asset_id</key><uuid>{assetId:D}</uuid><key>flags</key><integer>0</integer>
                    <key>permissions</key><map><key>owner_id</key><uuid>{GridFixture.Agent:D}</uuid>
                    <key>next_owner_mask</key><integer>2147483647</integer></map></map></llsd>
                    """),
                _ => throw new InvalidOperationException("Unexpected inventory request " + request.RequestUri),
            });
            var login = new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode,
                GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
            {
                SecureSession = GridFixture.SecureSession,
                Inventory = new LoginInventory(s_managementRoot,
                    [new LoginInventoryFolder(snapshotFolder, s_managementRoot, "Snapshots", 15, 1)]),
            };
            await using var client = grid.CreateClient(enableDisplayNames: false, login: login);
            try
            {
                await grid.ConnectAsync(client, token);
                var uploading = client.Uploads.UploadSnapshotAsync(image, cancellationToken: token);

                var request = await grid.Simulator.ExpectAsync(MessageId.AssetUploadRequest, token);
                var transactionId = new Guid(request.Body.AsSpan(0, 16), bigEndian: true);
                Assert.Equal(0, request.Body[16]);
                var inlineLength = BinaryPrimitives.ReadUInt16LittleEndian(request.Body.AsSpan(19));
                Assert.Equal(image.Length, inlineLength);
                assetId = LegacyAssetId(transactionId, GridFixture.SecureSession);
                grid.Simulator.Send(MessageId.AssetUploadComplete, 110,
                    AssetUploadCompleteBody(assetId, 0, true), PacketFlags.Reliable);

                var create = await grid.Simulator.ExpectAsync(MessageId.CreateInventoryItem, token);
                Assert.Equal(new byte[] { 0, 15, 0 }, create.Body.AsSpan(72, 3).ToArray());
                var callback = BinaryPrimitives.ReadUInt32LittleEndian(create.Body.AsSpan(32));
                grid.Simulator.Ack(112, create.Sequence);
                grid.Simulator.Send(MessageId.UpdateCreateInventoryItem, 113, InventoryCopyCallback(callback, false));

                var uploaded = await uploading.WaitAsync(token);
                Assert.Equal((itemId, assetId), (uploaded.ItemId, uploaded.AssetId));
                Assert.Equal(15, uploaded.Item.Item.InventoryType);
                Assert.Equal("(No Name)", uploaded.Item.Item.Name);
                Assert.Equal("(No Description)", uploaded.Item.Item.Description);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static Guid LegacyAssetId(Guid transactionId, Guid session)
        {
            Span<byte> input = stackalloc byte[32];
            transactionId.TryWriteBytes(input[..16], bigEndian: true, out _);
            session.TryWriteBytes(input[16..], bigEndian: true, out _);
            Span<byte> digest = stackalloc byte[16];
            System.Security.Cryptography.MD5.HashData(input, digest);
            return new Guid(digest, bigEndian: true);
        }

        private static byte[] AssetUploadCompleteBody(Guid assetId, byte assetType, bool success)
        {
            var body = new byte[18];
            assetId.TryWriteBytes(body, bigEndian: true, out _);
            body[16] = assetType;
            body[17] = success ? (byte)1 : (byte)0;
            return body;
        }

        private static ViewerBenefits TestBenefits()
        {
            return ViewerBenefits.Read(LlsdXml.Read(XDocument.Parse(BenefitsDocument)));
        }

        private static async Task SetObservedBalanceAsync(NameGrid grid, SecondLifeClient client, int amount, CancellationToken token, uint sequence = 1000)
        {
            using var balances = client.Subscribe<MoneyBalanceUpdatedEvent>();
            await using var reader = balances.ReadAllAsync(token).GetAsyncEnumerator(token);
            grid.Simulator.Send(MessageId.MoneyBalanceReply, sequence, MoneyReplyBody(GridFixture.Agent, Guid.Empty, amount));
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
