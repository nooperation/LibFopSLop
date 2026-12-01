using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        private static readonly Guid s_metadataThumbnail = new("f2000000-0000-0000-0000-000000000001");

        [Fact]
        public async Task AisItemAndFolderMetadataExposeThumbnailAndFavorite()
        {
            var token = TestContext.Current.CancellationToken;
            await WithInventoryManagementClientAsync((request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal(ManagementFolderPath(s_managementFolder), request.RequestUri!.AbsolutePath);
                Assert.Equal("?depth=0", request.RequestUri.Query);
                return Task.FromResult(GridFixture.Ok(FolderMetadataXml(s_managementFolder, s_managementRoot, -1,
                    s_metadataThumbnail, true, ItemFieldsXml(s_managementItem, "Target", "Description",
                        s_metadataThumbnail, true))));
            }, async (client, ct) =>
            {
                var contents = await client.Inventory.FetchFolderAsync(s_managementFolder,
                    InventorySource.Personal, ct);
                Assert.Equal((s_metadataThumbnail, true),
                    (contents.Folder.ThumbnailId!.Value, contents.Folder.Favorite));
                var item = Assert.Single(contents.Items);
                Assert.Equal((s_metadataThumbnail, true), (item.ThumbnailId!.Value, item.Favorite));
            });
        }

        [Fact]
        public async Task ItemThumbnailAndFavoritePatchOnlyChangesAndReadsBack()
        {
            var token = TestContext.Current.CancellationToken;
            Guid? thumbnail = null;
            var favorite = false;
            var patches = new List<LlsdXml.Map>();
            await WithInventoryManagementClientAsync(async (request, ct) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                Assert.Equal(ManagementItemPath(s_managementItem), path);
                if (request.Method == HttpMethod.Get)
                {
                    return GridFixture.Ok($"<llsd>{ItemFieldsXml(s_managementItem, "Target", "Description", thumbnail, favorite)}</llsd>");
                }

                Assert.Equal(HttpMethod.Patch, request.Method);
                var body = Assert.IsType<LlsdXml.Map>(
                    LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                patches.Add(body);
                if (body.Entries.TryGetValue("thumbnail", out var thumb))
                {
                    thumbnail = thumb is LlsdXml.Map map && map.Entries.TryGetValue("asset_id", out var asset)
                        && asset is LlsdXml.Scalar<string> text && Guid.TryParseExact(text.Data, "D", out var id)
                        ? id
                        : null;
                }

                if (body.Entries.TryGetValue("favorite", out var fav))
                {
                    favorite = fav is LlsdXml.Map map
                        && map.Entries.TryGetValue("toggled", out var toggled)
                        && toggled is LlsdXml.Scalar<bool> { Data: true };
                }

                return GridFixture.Ok("<llsd><map/></llsd>");
            }, async (client, ct) =>
            {
                var first = await client.Inventory.UpdateObjectThumbnailAsync(s_managementItem,
                    s_metadataThumbnail, ct);
                Assert.Equal((s_managementItem, s_managementFolder, false, (Guid?)s_metadataThumbnail, false),
                    (first.Id, first.ParentId, first.IsLink, first.ThumbnailId, first.Favorite));
                var unchanged = await client.Inventory.UpdateObjectThumbnailAsync(s_managementItem,
                    s_metadataThumbnail, ct);
                Assert.Equal(first, unchanged);
                Assert.Single(patches);

                var cleared = await client.Inventory.UpdateObjectThumbnailAsync(s_managementItem, null, ct);
                Assert.Null(cleared.ThumbnailId);
                var favored = await client.Inventory.UpdateObjectFavoriteAsync(s_managementItem, true, ct);
                Assert.True(favored.Favorite);
                var unfavored = await client.Inventory.UpdateObjectFavoriteAsync(s_managementItem, false, ct);
                Assert.False(unfavored.Favorite);
                Assert.Equal(4, patches.Count);

                var setThumbnail = Assert.IsType<LlsdXml.Map>(patches[0].Entries["thumbnail"]);
                Assert.Equal(s_metadataThumbnail.ToString("D"),
                    Assert.IsType<LlsdXml.Scalar<string>>(setThumbnail.Entries["asset_id"]).Data);
                Assert.Empty(Assert.IsType<LlsdXml.Map>(patches[1].Entries["thumbnail"]).Entries);
                var setFavorite = Assert.IsType<LlsdXml.Map>(patches[2].Entries["favorite"]);
                Assert.True(Assert.IsType<LlsdXml.Scalar<bool>>(setFavorite.Entries["toggled"]).Data);
                Assert.Empty(Assert.IsType<LlsdXml.Map>(patches[3].Entries["favorite"]).Entries);
            });
        }

        [Fact]
        public async Task LinkThumbnailAndFavoriteUseTheSameItemRoute()
        {
            var token = TestContext.Current.CancellationToken;
            Guid? thumbnail = null;
            var favorite = false;
            await WithInventoryManagementClientAsync(async (request, ct) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                Assert.Equal(ManagementItemPath(s_managementLink), path);
                if (request.Method == HttpMethod.Get)
                {
                    return GridFixture.Ok($"<llsd>{LinkFieldsXml(thumbnail, favorite)}</llsd>");
                }

                var body = Assert.IsType<LlsdXml.Map>(
                    LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                if (body.Entries.TryGetValue("thumbnail", out var thumb))
                {
                    thumbnail = thumb is LlsdXml.Map map && map.Entries.TryGetValue("asset_id", out var asset)
                        && asset is LlsdXml.Scalar<string> text && Guid.TryParseExact(text.Data, "D", out var id)
                        ? id
                        : null;
                }

                if (body.Entries.TryGetValue("favorite", out var fav))
                {
                    favorite = fav is LlsdXml.Map map
                        && map.Entries.TryGetValue("toggled", out var toggled)
                        && toggled is LlsdXml.Scalar<bool> { Data: true };
                }

                return GridFixture.Ok("<llsd><map/></llsd>");
            }, async (client, ct) =>
            {
                var updated = await client.Inventory.UpdateObjectFavoriteAsync(s_managementLink, true, ct);
                Assert.Equal((s_managementLink, s_managementFolder, true, true),
                    (updated.Id, updated.ParentId, updated.IsLink, updated.Favorite));
                var thumbed = await client.Inventory.UpdateObjectThumbnailAsync(s_managementLink,
                    s_metadataThumbnail, ct);
                Assert.Equal(s_metadataThumbnail, thumbed.ThumbnailId);
            });
        }

        [Fact]
        public async Task FolderThumbnailAndFavoritePatchTheCategoryRouteAndReadBack()
        {
            var token = TestContext.Current.CancellationToken;
            Guid? thumbnail = null;
            var favorite = false;
            var patches = new List<LlsdXml.Map>();
            await WithInventoryManagementClientAsync(async (request, ct) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (request.Method == HttpMethod.Get)
                {
                    Assert.Equal(ManagementFolderPath(s_managementFolder), path);
                    return GridFixture.Ok(FolderMetadataXml(s_managementFolder, s_managementRoot, -1,
                        thumbnail, favorite, null));
                }

                Assert.Equal(HttpMethod.Patch, request.Method);
                Assert.Equal($"/ais/category/{s_managementFolder:D}", path);
                var body = Assert.IsType<LlsdXml.Map>(
                    LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                patches.Add(body);
                if (body.Entries.TryGetValue("thumbnail", out var thumb))
                {
                    thumbnail = thumb is LlsdXml.Map map && map.Entries.TryGetValue("asset_id", out var asset)
                        && asset is LlsdXml.Scalar<string> text && Guid.TryParseExact(text.Data, "D", out var id)
                        ? id
                        : null;
                }

                if (body.Entries.TryGetValue("favorite", out var fav))
                {
                    favorite = fav is LlsdXml.Map map
                        && map.Entries.TryGetValue("toggled", out var toggled)
                        && toggled is LlsdXml.Scalar<bool> { Data: true };
                }

                return GridFixture.Ok("<llsd><map/></llsd>");
            }, async (client, ct) =>
            {
                var set = await client.Inventory.UpdateFolderThumbnailAsync(s_managementFolder,
                    s_metadataThumbnail, ct);
                Assert.Equal(s_metadataThumbnail, set.ThumbnailId);
                var cleared = await client.Inventory.UpdateFolderThumbnailAsync(s_managementFolder, null, ct);
                Assert.Null(cleared.ThumbnailId);
                var favored = await client.Inventory.UpdateFolderFavoriteAsync(s_managementFolder, true, ct);
                Assert.True(favored.Favorite);
                var unfavored = await client.Inventory.UpdateFolderFavoriteAsync(s_managementFolder, false, ct);
                Assert.False(unfavored.Favorite);
                Assert.Equal(4, patches.Count);
                Assert.True(Assert.IsType<LlsdXml.Scalar<bool>>(
                    Assert.IsType<LlsdXml.Map>(patches[2].Entries["favorite"]).Entries["toggled"]).Data);
                Assert.Empty(Assert.IsType<LlsdXml.Map>(patches[3].Entries["favorite"]).Entries);
            });
        }

        [Fact]
        public async Task InventoryAisDeltasArePublishedFromMutationReplies()
        {
            var token = TestContext.Current.CancellationToken;
            var removedCategory = new Guid("f3000000-0000-0000-0000-000000000001");
            var removedItem = new Guid("f3000000-0000-0000-0000-000000000002");
            var removedOther = new Guid("f3000000-0000-0000-0000-000000000003");
            var brokenLink = new Guid("f3000000-0000-0000-0000-000000000004");
            var createdItem = new Guid("f3000000-0000-0000-0000-000000000005");
            var createdCategory = new Guid("f3000000-0000-0000-0000-000000000006");
            var favorite = false;
            await WithInventoryManagementClientAsync(async (request, ct) =>
            {
                Assert.Equal(ManagementItemPath(s_managementItem), request.RequestUri!.AbsolutePath);
                if (request.Method == HttpMethod.Get)
                {
                    return GridFixture.Ok($"<llsd>{ItemFieldsXml(s_managementItem, "Target", "Description", null, favorite)}</llsd>");
                }

                var body = Assert.IsType<LlsdXml.Map>(
                    LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                favorite = body.Entries.ContainsKey("favorite");
                return GridFixture.Ok($"""
                    <llsd><map>
                    <key>_categories_removed</key><array><uuid>{removedCategory:D}</uuid></array>
                    <key>_category_items_removed</key><array><uuid>{removedItem:D}</uuid></array>
                    <key>_removed_items</key><array><uuid>{removedItem:D}</uuid><uuid>{removedOther:D}</uuid></array>
                    <key>_broken_links_removed</key><array><uuid>{brokenLink:D}</uuid></array>
                    <key>_created_items</key><array><uuid>{createdItem:D}</uuid></array>
                    <key>_created_categories</key><array><uuid>{createdCategory:D}</uuid></array>
                    <key>_updated_category_versions</key><map><key>{removedCategory:D}</key><integer>7</integer></map>
                    </map></llsd>
                    """);
            }, async (client, ct) =>
            {
                using var events = client.Subscribe<InventoryAisDeltaEvent>();
                await using var reader = events.ReadAllAsync(ct).GetAsyncEnumerator(ct);
                Assert.True((await client.Inventory.UpdateObjectFavoriteAsync(s_managementItem, true, ct)).Favorite);
                var delta = (await ExpectEventAsync<InventoryAisDeltaEvent>(reader, _ => true)).Delta;
                Assert.Equal(new[] { removedCategory, removedItem, removedOther, brokenLink }, delta.RemovedIds);
                Assert.Equal(new[] { createdItem }, delta.CreatedItemIds);
                Assert.Equal(new[] { createdCategory }, delta.CreatedCategoryIds);
                Assert.Equal(7, delta.UpdatedCategoryVersions[removedCategory]);
            });
        }

        private static string ItemFieldsXml(Guid itemId, string name, string description, Guid? thumbnail,
            bool favorite)
        {
            return $"""
                <map><key>item_id</key><uuid>{itemId:D}</uuid><key>parent_id</key><uuid>{s_managementFolder:D}</uuid>
                <key>type</key><string>clothing</string><key>inv_type</key><string>wearable</string>
                <key>name</key><string>{name}</string><key>desc</key><string>{description}</string>
                <key>thumbnail</key>{ThumbnailMap(thumbnail)}<key>favorite</key>{FavoriteMap(favorite)}
                </map>
                """;
        }

        private static string LinkFieldsXml(Guid? thumbnail, bool favorite)
        {
            return $"""
                <map><key>item_id</key><uuid>{s_managementLink:D}</uuid><key>parent_id</key><uuid>{s_managementFolder:D}</uuid>
                <key>type</key><string>link</string><key>linked_id</key><uuid>{s_managementItem:D}</uuid>
                <key>name</key><string>Target</string><key>desc</key><string>Link description</string>
                <key>thumbnail</key>{ThumbnailMap(thumbnail)}<key>favorite</key>{FavoriteMap(favorite)}
                </map>
                """;
        }

        private static string FolderMetadataXml(Guid id, Guid parentId, int type, Guid? thumbnail, bool favorite,
            string? itemXml)
        {
            var items = itemXml is null ? string.Empty : $"<key>{s_managementItem:D}</key>{itemXml}";
            return $"""
                <llsd><map><key>category_id</key><uuid>{id:D}</uuid><key>parent_id</key><uuid>{parentId:D}</uuid>
                <key>name</key><string>Folder</string><key>type_default</key><integer>{type}</integer>
                <key>version</key><integer>3</integer>
                <key>thumbnail</key>{ThumbnailMap(thumbnail)}<key>favorite</key>{FavoriteMap(favorite)}
                <key>_embedded</key><map><key>categories</key><map/><key>items</key><map>{items}</map>
                <key>links</key><map/></map></map></llsd>
                """;
        }

        private static string ThumbnailMap(Guid? thumbnail)
        {
            return thumbnail is { } id
                ? $"<map><key>asset_id</key><string>{id:D}</string></map>"
                : "<map/>";
        }

        private static string FavoriteMap(bool favorite)
        {
            return favorite ? "<map><key>toggled</key><boolean>true</boolean></map>" : "<map/>";
        }
    }
}
