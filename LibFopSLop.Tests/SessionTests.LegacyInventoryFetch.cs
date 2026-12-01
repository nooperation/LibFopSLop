using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        private static readonly Guid s_legacyItem = new("f5000000-0000-0000-0000-000000000001");
        private static readonly Guid s_legacyFolder = new("f5000000-0000-0000-0000-000000000002");
        private static readonly Guid s_legacyAsset = new("f5000000-0000-0000-0000-000000000003");
        private static readonly Guid s_legacyRoot = new("f5000000-0000-0000-0000-000000000004");
        private static readonly Guid s_legacyChild = new("f5000000-0000-0000-0000-000000000005");
        private static readonly Guid s_legacyChildItem = new("f5000000-0000-0000-0000-000000000006");
        private static readonly Guid s_legacyLink = new("f5000000-0000-0000-0000-000000000007");
        private static readonly Guid s_legacyLinkTarget = new("f5000000-0000-0000-0000-000000000008");

        [Fact]
        public async Task LegacyPersonalItemFetchUsesFetchInventory2WithoutAis()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var requests = 0;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.LegacyInventoryHandler = async (request, ct) =>
            {
                Interlocked.Increment(ref requests);
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("/legacy-inventory", request.RequestUri!.AbsolutePath);
                Assert.Equal(string.Empty, request.RequestUri.Query);
                var body = Assert.IsType<LlsdXml.Map>(
                    LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                Assert.Equal(GridFixture.Agent,
                    Assert.IsType<LlsdXml.Scalar<Guid>>(body.Entries["agent_id"]).Data);
                var item = Assert.IsType<LlsdXml.Map>(
                    Assert.Single(Assert.IsType<LlsdXml.Array>(body.Entries["items"]).Items));
                Assert.Equal(GridFixture.Agent,
                    Assert.IsType<LlsdXml.Scalar<Guid>>(item.Entries["owner_id"]).Data);
                Assert.Equal(s_legacyItem, Assert.IsType<LlsdXml.Scalar<Guid>>(item.Entries["item_id"]).Data);
                return GridFixture.Ok(LegacyItemsReply("Legacy Shirt"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);

            try
            {
                await grid.ConnectAsync(client, token);
                var details = await client.Inventory.FetchItemDetailsAsync(s_legacyItem,
                    InventorySource.Personal, token);

                Assert.Equal(1, Volatile.Read(ref requests));
                Assert.Equal((s_legacyItem, s_legacyFolder, "Legacy Shirt", "From v1"),
                    (details.Item.Id, details.Item.ParentId, details.Item.Name, details.Item.Description));
                Assert.Equal(s_legacyAsset, details.AssetId);
                Assert.Equal(GridFixture.Agent, details.OwnerId);
                Assert.Equal(0x7FFFFFFFu, details.BaseMask!.Value);
                Assert.Equal("not", details.SaleType);
                Assert.Equal(0, details.SalePrice);
                Assert.Equal(1700000000, details.CreatedAt!.Value.ToUnixTimeSeconds());
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LegacyLibraryItemFetchUsesFetchLib2AndTheLoginOwner()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var requests = 0;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.LegacyLibraryHandler = async (request, ct) =>
            {
                Interlocked.Increment(ref requests);
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("/legacy-library", request.RequestUri!.AbsolutePath);
                var body = Assert.IsType<LlsdXml.Map>(
                    LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                Assert.Equal(GridFixture.Agent,
                    Assert.IsType<LlsdXml.Scalar<Guid>>(body.Entries["agent_id"]).Data);
                var item = Assert.IsType<LlsdXml.Map>(
                    Assert.Single(Assert.IsType<LlsdXml.Array>(body.Entries["items"]).Items));
                Assert.Equal(s_libraryOwner,
                    Assert.IsType<LlsdXml.Scalar<Guid>>(item.Entries["owner_id"]).Data);
                Assert.Equal(s_legacyItem, Assert.IsType<LlsdXml.Scalar<Guid>>(item.Entries["item_id"]).Data);
                return GridFixture.Ok(LegacyItemsReply("Library Shirt"));
            };
            var login = new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode,
                GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
            {
                LibraryOwnerId = s_libraryOwner,
            };
            await using var client = grid.CreateClient(enableDisplayNames: false, login: login);

            try
            {
                await grid.ConnectAsync(client, token);
                var details = await client.Inventory.FetchItemDetailsAsync(s_legacyItem,
                    InventorySource.Library, token);

                Assert.Equal(1, Volatile.Read(ref requests));
                Assert.Equal("Library Shirt", details.Item.Name);
                Assert.Equal(s_legacyFolder, details.Item.ParentId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LegacyLibraryItemFetchWithoutALoginOwnerFailsBeforeRequesting()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var requests = 0;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.LegacyLibraryHandler = (_, _) =>
            {
                Interlocked.Increment(ref requests);
                return Task.FromResult(GridFixture.Ok(LegacyItemsReply("Library Shirt")));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);

            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    client.Inventory.FetchItemDetailsAsync(s_legacyItem, InventorySource.Library, token));
                Assert.Equal("LibraryOwnerUnavailable", error.Message);
                Assert.Equal(0, Volatile.Read(ref requests));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LegacyFolderFetchUsesFetchInventoryDescendents2AndSplitsLinks()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var requests = 0;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.LegacyInventoryFolderHandler = async (request, ct) =>
            {
                Interlocked.Increment(ref requests);
                var folder = await ReadLegacyFolderRequestAsync(request, ct);
                Assert.Equal(s_legacyFolder, Assert.IsType<LlsdXml.Scalar<Guid>>(folder.Entries["folder_id"]).Data);
                Assert.Equal(GridFixture.Agent, Assert.IsType<LlsdXml.Scalar<Guid>>(folder.Entries["owner_id"]).Data);
                Assert.Equal(1, Assert.IsType<LlsdXml.Scalar<int>>(folder.Entries["sort_order"]).Data);
                Assert.True(Assert.IsType<LlsdXml.Scalar<bool>>(folder.Entries["fetch_folders"]).Data);
                Assert.True(Assert.IsType<LlsdXml.Scalar<bool>>(folder.Entries["fetch_items"]).Data);
                return GridFixture.Ok(LegacyFolderReply(s_legacyFolder, GridFixture.Agent, 7,
                    LegacyCategoryRow(s_legacyChild, s_legacyFolder, -1, "Child"),
                    LegacyItemRow(s_legacyItem, s_legacyFolder, "Root item")
                    + LegacyLinkRow(s_legacyLink, s_legacyFolder, s_legacyLinkTarget, "Link")));
            };
            var login = LegacyLogin(s_legacyRoot,
                new LoginInventoryFolder(s_legacyFolder, s_legacyRoot, "Folder", -1, 5),
                new LoginInventoryFolder(s_legacyChild, s_legacyFolder, "Child", -1, 3));
            await using var client = grid.CreateClient(enableDisplayNames: false, login: login);

            try
            {
                await grid.ConnectAsync(client, token);
                var contents = await client.Inventory.FetchFolderAsync(s_legacyFolder, InventorySource.Personal, 0, token);

                Assert.Equal(1, Volatile.Read(ref requests));
                Assert.Equal(new InventoryFolder(s_legacyFolder, s_legacyRoot, "Folder", -1, 7), contents.Folder);
                Assert.Equal(new InventoryFolder(s_legacyChild, s_legacyFolder, "Child", -1, null),
                    Assert.Single(contents.Folders));
                var item = Assert.Single(contents.Items);
                Assert.Equal((s_legacyItem, s_legacyFolder, "Root item", 6, 6),
                    (item.Id, item.ParentId, item.Name, item.AssetType, item.InventoryType));
                var link = Assert.Single(contents.Links);
                Assert.Equal((s_legacyLink, s_legacyFolder, s_legacyLinkTarget, false),
                    (link.Id, link.ParentId, link.TargetId, link.IsFolderLink));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LegacyFolderFetchRecursesChildPagesWhenDepthIsSet()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var pages = new List<Guid>();
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.LegacyInventoryFolderHandler = async (request, ct) =>
            {
                var folder = await ReadLegacyFolderRequestAsync(request, ct);
                var id = Assert.IsType<LlsdXml.Scalar<Guid>>(folder.Entries["folder_id"]).Data;
                lock (pages)
                {
                    pages.Add(id);
                }

                return id == s_legacyFolder
                    ? GridFixture.Ok(LegacyFolderReply(id, GridFixture.Agent, 7,
                        LegacyCategoryRow(s_legacyChild, id, -1, "Child"),
                        LegacyItemRow(s_legacyItem, id, "Root item")))
                    : id == s_legacyChild
                        ? GridFixture.Ok(LegacyFolderReply(id, GridFixture.Agent, 9, string.Empty,
                            LegacyItemRow(s_legacyChildItem, id, "Child item")))
                        : throw new Xunit.Sdk.XunitException("Unexpected legacy folder page.");
            };
            var login = LegacyLogin(s_legacyRoot,
                new LoginInventoryFolder(s_legacyFolder, s_legacyRoot, "Folder", -1, 5),
                new LoginInventoryFolder(s_legacyChild, s_legacyFolder, "Child", -1, 3));
            await using var client = grid.CreateClient(enableDisplayNames: false, login: login);

            try
            {
                await grid.ConnectAsync(client, token);
                var contents = await client.Inventory.FetchFolderAsync(s_legacyFolder, InventorySource.Personal, 1, token);

                Assert.Equal(new[] { s_legacyFolder, s_legacyChild }, pages);
                Assert.Equal(9, contents.Folders.Single(child => child.Id == s_legacyChild).Version);
                Assert.Contains(contents.Items, item => item.Id == s_legacyItem && item.ParentId == s_legacyFolder);
                Assert.Contains(contents.Items, item => item.Id == s_legacyChildItem && item.ParentId == s_legacyChild);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LegacyLibraryFolderFetchUsesFetchLibDescendents2AndTheLoginOwner()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var requests = 0;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.LegacyLibraryFolderHandler = async (request, ct) =>
            {
                Interlocked.Increment(ref requests);
                var folder = await ReadLegacyFolderRequestAsync(request, ct);
                Assert.Equal(s_legacyFolder, Assert.IsType<LlsdXml.Scalar<Guid>>(folder.Entries["folder_id"]).Data);
                Assert.Equal(s_libraryOwner, Assert.IsType<LlsdXml.Scalar<Guid>>(folder.Entries["owner_id"]).Data);
                return GridFixture.Ok(LegacyFolderReply(s_legacyFolder, s_libraryOwner, 11, string.Empty,
                    LegacyItemRow(s_legacyItem, s_legacyFolder, "Library item")));
            };
            var login = new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode,
                GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
            {
                LibraryOwnerId = s_libraryOwner,
                Library = new LoginInventory(s_legacyRoot,
                    [new LoginInventoryFolder(s_legacyFolder, s_legacyRoot, "Library Folder", 6, 4)]),
            };
            await using var client = grid.CreateClient(enableDisplayNames: false, login: login);

            try
            {
                await grid.ConnectAsync(client, token);
                var contents = await client.Inventory.FetchFolderAsync(s_legacyFolder, InventorySource.Library, token);

                Assert.Equal(1, Volatile.Read(ref requests));
                Assert.Equal(new InventoryFolder(s_legacyFolder, s_legacyRoot, "Library Folder", 6, 11), contents.Folder);
                Assert.Equal("Library item", Assert.Single(contents.Items).Name);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static LoginData LegacyLogin(Guid root, params LoginInventoryFolder[] folders)
        {
            return new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode,
                GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
            {
                Inventory = new LoginInventory(root, folders),
            };
        }

        private static async Task<LlsdXml.Map> ReadLegacyFolderRequestAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            var body = Assert.IsType<LlsdXml.Map>(
                LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
            return Assert.IsType<LlsdXml.Map>(
                Assert.Single(Assert.IsType<LlsdXml.Array>(body.Entries["folders"]).Items));
        }

        private static string LegacyFolderReply(Guid folderId, Guid ownerId, int version, string categories, string items)
        {
            return $"""
                <llsd><map><key>folders</key><array><map>
                <key>folder_id</key><uuid>{folderId:D}</uuid>
                <key>owner_id</key><uuid>{ownerId:D}</uuid>
                <key>version</key><integer>{version}</integer>
                <key>descendents</key><integer>8</integer>
                <key>categories</key><array>{categories}</array>
                <key>items</key><array>{items}</array>
                </map></array></map></llsd>
                """;
        }

        private static string LegacyCategoryRow(Guid id, Guid parentId, int type, string name)
        {
            return $"""
                <map><key>category_id</key><uuid>{id:D}</uuid><key>parent_id</key><uuid>{parentId:D}</uuid>
                <key>type</key><integer>{type}</integer><key>name</key><string>{name}</string></map>
                """;
        }

        private static string LegacyItemRow(Guid id, Guid parentId, string name)
        {
            return $"""
                <map><key>item_id</key><uuid>{id:D}</uuid><key>parent_id</key><uuid>{parentId:D}</uuid>
                <key>type</key><string>object</string><key>inv_type</key><string>object</string>
                <key>name</key><string>{name}</string><key>desc</key><string></string>
                <key>asset_id</key><uuid>{s_legacyAsset:D}</uuid></map>
                """;
        }

        private static string LegacyLinkRow(Guid id, Guid parentId, Guid targetId, string name)
        {
            return $"""
                <map><key>item_id</key><uuid>{id:D}</uuid><key>parent_id</key><uuid>{parentId:D}</uuid>
                <key>type</key><string>link</string><key>inv_type</key><string>object</string>
                <key>name</key><string>{name}</string><key>desc</key><string></string>
                <key>asset_id</key><uuid>{targetId:D}</uuid></map>
                """;
        }

        private static string LegacyItemsReply(string name)
        {
            return $"""
                <llsd><map><key>items</key><array><map>
                <key>item_id</key><uuid>{s_legacyItem:D}</uuid>
                <key>parent_id</key><uuid>{s_legacyFolder:D}</uuid>
                <key>type</key><string>clothing</string>
                <key>inv_type</key><string>wearable</string>
                <key>name</key><string>{name}</string>
                <key>desc</key><string>From v1</string>
                <key>asset_id</key><uuid>{s_legacyAsset:D}</uuid>
                <key>flags</key><binary encoding="base64">AAAAAA==</binary>
                <key>creation_date</key><integer>1700000000</integer>
                <key>permissions</key><map>
                <key>creator_id</key><uuid>{GridFixture.Agent:D}</uuid>
                <key>owner_id</key><uuid>{GridFixture.Agent:D}</uuid>
                <key>last_owner_id</key><uuid>{GridFixture.Agent:D}</uuid>
                <key>group_id</key><uuid>{Guid.Empty:D}</uuid>
                <key>is_owner_group</key><boolean>false</boolean>
                <key>base_mask</key><integer>2147483647</integer>
                <key>owner_mask</key><integer>2147483647</integer>
                <key>group_mask</key><integer>0</integer>
                <key>everyone_mask</key><integer>0</integer>
                <key>next_owner_mask</key><integer>2147483647</integer>
                </map>
                <key>sale_info</key><map><key>sale_type</key><string>not</string>
                <key>sale_price</key><integer>0</integer></map>
                </map></array></map></llsd>
                """;
        }
    }
}
