using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        private static readonly Guid s_managementRoot = new("f1000000-0000-0000-0000-000000000001");
        private static readonly Guid s_managementFolder = new("f1000000-0000-0000-0000-000000000002");
        private static readonly Guid s_managementItem = new("f1000000-0000-0000-0000-000000000003");
        private static readonly Guid s_managementLink = new("f1000000-0000-0000-0000-000000000004");
        private static readonly Guid s_managementSpecial = new("f1000000-0000-0000-0000-000000000005");

        [Fact]
        public async Task InventoryManagementPatchesOnlyChangedMetadataAndReadsBack()
        {
            var name = "Before";
            var description = "Old description";
            var writes = 0;
            var reads = 0;
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                if (request.RequestUri!.AbsolutePath == ManagementItemPath(s_managementItem))
                {
                    if (request.Method == HttpMethod.Get)
                    {
                        reads++;
                        return ManagementItem(name, description);
                    }

                    Assert.Equal(HttpMethod.Patch, request.Method);
                    Assert.Equal("", request.RequestUri.Query);
                    Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType!.MediaType);
                    var patch = XElement.Parse(await request.Content.ReadAsStringAsync(token));
                    if (++writes == 1)
                    {
                        Assert.Equal(new[] { "name", "desc" }, patch.Descendants("key").Select(key => key.Value));
                        Assert.Equal(new[] { "After", "" }, patch.Descendants("string").Select(value => value.Value));
                        name = "After";
                        description = "";
                    }
                    else
                    {
                        Assert.Equal("desc", patch.Descendants("key").Single().Value);
                        description = patch.Descendants("string").Single().Value;
                    }

                    return GridFixture.Ok("<llsd><map/></llsd>");
                }

                return ManagementOrdinaryFolder(request);
            }, async (client, token) =>
            {
                await Assert.ThrowsAsync<ArgumentException>(() => client.Inventory.UpdateItemMetadataAsync(s_managementItem, cancellationToken: token));
                await Assert.ThrowsAsync<ArgumentException>(() => client.Inventory.UpdateItemMetadataAsync(s_managementItem, description: "Bad|description", cancellationToken: token));

                var changed = await client.Inventory.UpdateItemMetadataAsync(s_managementItem, "After", "", token);
                Assert.Equal((s_managementItem, s_managementFolder, "After", ""), (changed.Id, changed.ParentId, changed.Name, changed.Description));
                Assert.Equal(changed, await client.Inventory.UpdateItemMetadataAsync(s_managementItem, "After", "", token));

                var described = await client.Inventory.UpdateItemMetadataAsync(s_managementItem, description: "New description", cancellationToken: token);
                Assert.Equal(("After", "New description"), (described.Name, described.Description));
                Assert.Equal(2, writes);
                Assert.Equal(5, reads);
            });
        }

        [Fact]
        public async Task InventoryManagementUpdatesItemNameDescriptionAndPermissionMasks()
        {
            var name = "Before";
            var description = "Old description";
            var ownerMask = 0x7FFFFFFFu;
            var nextOwnerMask = 0u;
            var patches = 0;
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                if (request.RequestUri!.AbsolutePath != ManagementItemPath(s_managementItem))
                {
                    return ManagementOrdinaryFolder(request);
                }

                if (request.Method == HttpMethod.Get)
                {
                    return ManagementItem(name, description, ownerMask: ownerMask, nextOwnerMask: nextOwnerMask);
                }

                Assert.Equal(HttpMethod.Patch, request.Method);
                patches++;
                var patch = XElement.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Contains(patch.Descendants("key"), key => key.Value == "permissions");
                var permissions = patch.Descendants("map").Last();
                var values = permissions.Descendants("integer").Select(value => value.Value).ToArray();
                ownerMask = uint.Parse(values[^2], System.Globalization.CultureInfo.InvariantCulture);
                nextOwnerMask = uint.Parse(values[^1], System.Globalization.CultureInfo.InvariantCulture) & 0x000FE000; // As the grid does
                static string Field(XElement document, string key)
                {
                    return document.Descendants("key")
                        .First(element => element.Value == key)
                        .ElementsAfterSelf()
                        .First()
                        .Value;
                }

                name = Field(patch, "name");
                description = Field(patch, "desc");
                return GridFixture.Ok("<llsd><map/></llsd>");
            }, async (client, token) =>
            {
                await Assert.ThrowsAsync<ArgumentException>(
                    () => client.Inventory.UpdateItemPropertiesAsync(s_managementItem, cancellationToken: token));

                var updated = await client.Inventory.UpdateItemPropertiesAsync(
                    s_managementItem,
                    "After",
                    "New description",
                    0x00004000,
                    0x7000C000,
                    token);

                Assert.Equal(("After", "New description"), (updated.Item.Name, updated.Item.Description));
                Assert.Equal(0x00004000u, updated.OwnerMask);
                Assert.Equal(0x0000C000u, updated.NextOwnerMask);
                Assert.Equal(1, patches);
            });
        }

        [Fact]
        public async Task InventoryManagementRejectsSuccessfulPatchWithoutMatchingReadback()
        {
            var writes = 0;
            await WithInventoryManagementClientAsync((request, _) =>
            {
                if (request.RequestUri!.AbsolutePath != ManagementItemPath(s_managementItem))
                {
                    return Task.FromResult(ManagementOrdinaryFolder(request));
                }

                if (request.Method == HttpMethod.Get)
                {
                    return Task.FromResult(ManagementItem("Before", "Unchanged"));
                }

                Assert.Equal(HttpMethod.Patch, request.Method);
                writes++;
                return Task.FromResult(GridFixture.Ok("<llsd><map/></llsd>"));
            }, async (client, token) =>
            {
                var error = await Assert.ThrowsAsync<GridException>(() => client.Inventory.UpdateItemMetadataAsync(s_managementItem, "After", cancellationToken: token));
                Assert.Equal(GridErrorCode.InvalidCapabilityResponse, error.Code);
                Assert.Equal(1, writes);
            });
        }

        [Fact]
        public async Task InventoryManagementCreatesAndRemovesOnlyAnOrdinaryItemLink()
        {
            var hasLink = false;
            var writes = new List<HttpMethod>();
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (request.Method == HttpMethod.Get)
                {
                    if (path == ManagementItemPath(s_managementItem))
                    {
                        return ManagementItem("Target", "Link description");
                    }

                    return ManagementOrdinaryFolder(request, hasLink);
                }

                writes.Add(request.Method);
                if (request.Method == HttpMethod.Post)
                {
                    Assert.Equal($"/ais/category/{s_managementFolder:D}", path);
                    Assert.StartsWith("?tid=", request.RequestUri.Query);
                    Assert.True(Guid.TryParseExact(request.RequestUri.Query[5..], "D", out var tid));
                    Assert.NotEqual(Guid.Empty, tid);
                    var post = XElement.Parse(await request.Content!.ReadAsStringAsync(token));
                    Assert.Equal(new[] { "links", "linked_id", "type", "inv_type", "name", "desc" }, post.Descendants("key").Select(key => key.Value));
                    Assert.Equal(s_managementItem.ToString("D"), post.Descendants("uuid").Single().Value);
                    Assert.Equal(new[] { "24", "18" }, post.Descendants("integer").Select(value => value.Value));
                    Assert.Equal(new[] { "Target", "Link description" }, post.Descendants("string").Select(value => value.Value));
                    hasLink = true;
                    return GridFixture.Ok($"<llsd><map><key>_created_items</key><array><uuid>{s_managementLink:D}</uuid></array></map></llsd>");
                }

                Assert.Equal(HttpMethod.Delete, request.Method);
                Assert.Equal(ManagementItemPath(s_managementLink), path);
                Assert.Null(request.Content);
                hasLink = false;
                return GridFixture.Ok("<llsd><map/></llsd>");
            }, async (client, token) =>
            {
                var link = await client.Inventory.CreateItemLinkAsync(s_managementFolder, s_managementItem, token);
                Assert.Equal((s_managementLink, s_managementFolder, s_managementItem, false), (link.Id, link.ParentId, link.TargetId, link.IsFolderLink));
                await Assert.ThrowsAsync<InvalidOperationException>(() => client.Inventory.RemoveItemLinkAsync(s_managementFolder, s_managementItem, token));
                await client.Inventory.RemoveItemLinkAsync(s_managementFolder, link.Id, token);

                Assert.Equal(new[] { HttpMethod.Post, HttpMethod.Delete }, writes);
            });
        }

        [Theory]
        [InlineData(14)]
        [InlineData(46)]
        [InlineData(53)]
        public async Task InventoryManagementRejectsAnOrdinaryFolderNestedUnderSpecialInventory(int specialType)
        {
            await WithInventoryManagementClientAsync((request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                var response = request.RequestUri!.AbsolutePath switch
                {
                    var path when path == ManagementItemPath(s_managementItem) => ManagementItem("Target", "Description"),
                    var path when path == ManagementFolderPath(s_managementFolder) => ManagementFolder(s_managementFolder, s_managementSpecial, -1, true),
                    var path when path == ManagementFolderPath(s_managementSpecial) => ManagementFolder(s_managementSpecial, s_managementRoot, specialType),
                    _ => throw new InvalidOperationException("Unexpected inventory request."),
                };

                return Task.FromResult(response);
            }, async (client, token) =>
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => client.Inventory.UpdateItemMetadataAsync(s_managementItem, "After", cancellationToken: token));
                await Assert.ThrowsAsync<InvalidOperationException>(() => client.Inventory.CreateItemLinkAsync(s_managementFolder, s_managementItem, token));
                await Assert.ThrowsAsync<InvalidOperationException>(() => client.Inventory.RemoveItemLinkAsync(s_managementFolder, s_managementLink, token));
            });
        }

        [Theory]
        [InlineData(16)]
        [InlineData(23)]
        [InlineData(47)]
        [InlineData(48)]
        [InlineData(50)]
        public async Task ItemsInPlacesWithTheirOwnRulesCanBeRenamedButNoneArePutThere(int folderType)
        {
            var name = "Before";
            await WithInventoryManagementClientAsync((request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (request.Method == HttpMethod.Patch)
                {
                    name = "After";
                    return Task.FromResult(GridFixture.Ok("<llsd><map/></llsd>"));
                }

                return Task.FromResult(path == ManagementItemPath(s_managementItem) ? ManagementItem(name, "Description")
                    : path == ManagementFolderPath(s_managementFolder) ? ManagementFolder(s_managementFolder, s_managementRoot, folderType)
                    : ManagementFolder(s_managementRoot, Guid.Empty, 8));
            }, async (client, token) =>
            {
                Assert.Equal("After", (await client.Inventory.UpdateItemMetadataAsync(s_managementItem, "After", cancellationToken: token)).Name);
                // A notecard
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    client.Inventory.CreateItemAsync(s_managementFolder, "New", string.Empty, 7, 7, nextOwnerMask: 0, cancellationToken: token));
            });
        }

        [Fact]
        public async Task InventoryManagementRejectsLinkTargetsAndMismatchedItemIdsBeforeAnyWrite()
        {
            await WithInventoryManagementClientAsync((request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                var response = request.RequestUri!.AbsolutePath switch
                {
                    var path when path == ManagementItemPath(s_managementLink) => GridFixture.Ok($"<llsd><map>{ManagementLinkFields()}</map></llsd>"),
                    var path when path == ManagementItemPath(s_managementItem) => ManagementItem("Wrong item", "Description", s_managementLink),
                    _ => throw new InvalidOperationException("Unexpected inventory request."),
                };

                return Task.FromResult(response);
            }, async (client, token) =>
            {
                await Assert.ThrowsAsync<InventoryLinkException>(() => client.Inventory.CreateItemLinkAsync(s_managementFolder, s_managementLink, token));
                await Assert.ThrowsAsync<InventoryLinkException>(() => client.Inventory.UpdateItemMetadataAsync(s_managementLink, "After", cancellationToken: token));
                var error = await Assert.ThrowsAsync<GridException>(() => client.Inventory.UpdateItemMetadataAsync(s_managementItem, "After", cancellationToken: token));
                Assert.Equal(GridErrorCode.InvalidCapabilityResponse, error.Code);
            });
        }

        [Fact]
        public async Task InventoryFetchesUseViewerDepthSubsetAndLinkQueries()
        {
            var folder = s_managementFolder;
            var queries = new List<string>();
            var response = $"""
                <llsd><map><key>category_id</key><uuid>{folder:D}</uuid><key>parent_id</key><uuid>{s_managementRoot:D}</uuid>
                <key>type_default</key><integer>-1</integer><key>name</key><string>Fixture</string><key>version</key><integer>1</integer>
                <key>_embedded</key><map><key>categories</key><map/><key>items</key><map/><key>links</key><map/></map></map></llsd>
                """;
            var orphanId = new Guid("f1000000-0000-0000-0000-000000000099");
            await WithInventoryManagementClientAsync((request, _) =>
            {
                queries.Add(request.RequestUri!.AbsolutePath + request.RequestUri.Query);
                if (request.RequestUri.AbsolutePath == "/ais/orphans")
                {
                    return Task.FromResult(GridFixture.Ok($"""
                        <llsd><map><key>_embedded</key><map><key>items</key><map>
                        <key>{orphanId:D}</key><map><key>item_id</key><uuid>{orphanId:D}</uuid>
                        <key>parent_id</key><uuid>{folder:D}</uuid><key>type</key><string>object</string>
                        <key>inv_type</key><string>object</string><key>name</key><string>Orphan</string>
                        <key>desc</key><string>Orphan item</string></map></map></map></map></llsd>
                        """));
                }

                return Task.FromResult(GridFixture.Ok(response));
            }, async (client, token) =>
            {
                _ = await client.Inventory.FetchFolderAsync(folder, InventorySource.Personal, 75, token);
                _ = await client.Inventory.FetchSubsetAsync(folder, [s_managementItem, s_managementLink], depth: 2, cancellationToken: token);
                _ = await client.Inventory.FetchLinksAsync(folder, InventorySource.Personal, token);
                var orphans = await client.Inventory.FetchOrphansAsync(token);
                Assert.Equal(orphanId, Assert.Single(orphans).Id);
            });

            Assert.Equal(new[]
            {
                $"/ais/category/{folder:D}/children?depth=50",
                $"/ais/category/{folder:D}/children?depth=2&children={s_managementItem:D},{s_managementLink:D}",
                $"/ais/category/{folder:D}/links",
                "/ais/orphans",
            }, queries);
        }

        [Fact]
        public async Task DamagedEntriesDoNotHideTheRestOfAFolder()
        {
            var item = Guid.NewGuid();
            var inner = Guid.NewGuid();
            var link = Guid.NewGuid();
            var elsewhere = Guid.NewGuid();
            var lost = Guid.NewGuid();
            string Item(Guid key, Guid id, Guid parent) => $"<key>{key:D}</key><map><key>item_id</key><uuid>{id:D}</uuid><key>parent_id</key><uuid>{parent:D}</uuid><key>type</key><string>object</string><key>name</key><string>Item</string></map>";
            string Folder(Guid id, Guid parent) => $"<key>{id:D}</key><map><key>category_id</key><uuid>{id:D}</uuid><key>parent_id</key><uuid>{parent:D}</uuid><key>type_default</key><integer>-1</integer><key>name</key><string>Folder</string><key>version</key><integer>1</integer></map>";
            var response = $"""
                <llsd><map><key>category_id</key><uuid>{s_managementFolder:D}</uuid><key>parent_id</key><uuid>{s_managementRoot:D}</uuid>
                <key>type_default</key><integer>FOLDERTYPE</integer><key>name</key><string>Fixture</string><key>version</key><integer>1</integer>
                <key>_embedded</key><map>
                <key>categories</key><map>{Folder(inner, s_managementFolder)}{Folder(Guid.NewGuid(), elsewhere)}<key>{Guid.NewGuid():D}</key><string/></map>
                <key>items</key><map>{Item(item, item, inner)}{Item(Guid.NewGuid(), Guid.NewGuid(), inner)}{Item(elsewhere, elsewhere, elsewhere)}<key>{Guid.NewGuid():D}</key><map/></map>
                <key>links</key><map><key>{link:D}</key><map><key>item_id</key><uuid>{link:D}</uuid><key>parent_id</key><uuid>{s_managementFolder:D}</uuid>
                <key>type</key><string>link</string><key>linked_id</key><uuid>{lost:D}</uuid>
                <key>_embedded</key><map><key>item</key><map><key>item_id</key><uuid>{lost:D}</uuid><key>parent_id</key><uuid>{Guid.Empty:D}</uuid><key>type</key><string>object</string></map></map></map></map>
                </map></map></llsd>
                """;
            await WithInventoryManagementClientAsync((request, _) =>
                Task.FromResult(GridFixture.Ok(response.Replace("FOLDERTYPE", request.RequestUri!.AbsolutePath.Contains("current", StringComparison.Ordinal) ? "46" : "-1"))), async (client, token) =>
            {
                var contents = await client.Inventory.FetchFolderAsync(s_managementFolder, InventorySource.Personal, 2, token);
                Assert.Equal(inner, Assert.Single(contents.Folders).Id);
                Assert.Equal(item, Assert.Single(contents.Items).Id);
                Assert.Equal(lost, Assert.Single(contents.Links).Item?.Id);
                Assert.Equal(5, contents.Damaged);

                // What is worn is never read in part
                var error = await Assert.ThrowsAsync<GridException>(() => client.Appearance.FetchCurrentOutfitAsync(token));
                Assert.Equal(GridErrorCode.InvalidCapabilityResponse, error.Code);
            });
        }

        [Fact]
        public async Task ItemsInNoFolderAreMovedIntoLostAndFound()
        {
            var peer = new SimulatorFixture();
            var lostAndFound = Guid.NewGuid();
            var login = new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode, GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
            {
                Inventory = new LoginInventory(s_managementRoot, [new LoginInventoryFolder(lostAndFound, s_managementRoot, "Lost And Found", 16, 1)]),
            };
            var ids = Enumerable.Range(0, 21).Select(static _ => Guid.NewGuid()).ToArray();

            // One names the null folder, one names none, and one entry is damaged
            var rows = string.Concat(ids.Select((id, index) => $"""
                <key>{id:D}</key><map><key>item_id</key><uuid>{id:D}</uuid>{(index == 0 ? string.Empty : $"<key>parent_id</key><uuid>{Guid.Empty:D}</uuid>")}
                <key>type</key><string>object</string><key>name</key><string>Lost</string></map>
                """)) + $"<key>{Guid.NewGuid():D}</key><map><key>name</key><string>Damaged</string></map>";
            await WithInventoryManagementClientAsync((request, _) =>
            {
                Assert.Equal("/ais/orphans", request.RequestUri!.AbsolutePath);
                return Task.FromResult(GridFixture.Ok($"<llsd><map><key>_embedded</key><map><key>items</key><map>{rows}</map></map></map></llsd>"));
            }, async (client, token) =>
            {
                var recovering = client.Inventory.RecoverLostItemsAsync(token);
                var first = await peer.ExpectAsync(MessageId.MoveInventoryItem, token);
                peer.Ack(110, first.Sequence);
                var second = await peer.ExpectAsync(MessageId.MoveInventoryItem, token);
                peer.Ack(111, second.Sequence);
                Assert.Equal([20, 1], new int[] { first.Body[33], second.Body[33] });
                Assert.Equal((byte)0, first.Body[32]);
                Assert.Equal(lostAndFound, new Guid(second.Body.AsSpan(50, 16), bigEndian: true));
                var recovered = await recovering;
                Assert.Equal(ids.Order(), recovered.Select(item => item.Id).Order());
                Assert.All(recovered, item => Assert.Equal(lostAndFound, item.ParentId));
            }, peer, login);
        }

        private static async Task WithInventoryManagementClientAsync(
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> ais,
            Func<SecondLifeClient, CancellationToken, Task> exercise,
            SimulatorFixture? peer = null,
            LoginData? login = null,
            TimeProvider? time = null,
            bool eventQueue = false,
            bool notecards = false,
            bool taskInventory = false,
            bool personalScripts = false,
            bool gestures = false,
            bool groupInvite = false,
            bool settingsInventory = false,
            bool settingsTaskGranted = true,
            bool materials = false,
            bool materialsTaskGranted = true)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var simulator = peer ?? new SimulatorFixture();
            using var http = new GridHttp(new StubHttpHandler((request, ct) => request.RequestUri == GridFixture.Seed
                ? Task.FromResult(GridFixture.Ok($"""
                    <llsd><map><key>InventoryAPIv3</key><uri>https://example.invalid/ais</uri>
                    <key>LibraryAPIv3</key><uri>https://example.invalid/library</uri>
                    {(eventQueue ? "<key>EventQueueGet</key><uri>https://example.invalid/queue</uri>" : "")}
                    {(taskInventory ? "<key>RequestTaskInventory</key><uri>https://example.invalid/task-inventory</uri>" : "")}
                    {(personalScripts ? "<key>UpdateScriptAgent</key><uri>https://example.invalid/script-update</uri>" : "")}
                    {(gestures ? "<key>UpdateGestureAgentInventory</key><uri>https://example.invalid/gesture-upload</uri><key>UpdateGestureTaskInventory</key><uri>https://example.invalid/gesture-task-upload</uri>" : "")}
                    {(groupInvite ? "<key>AcceptGroupInvite</key><uri>https://example.invalid/group-invite</uri><key>DeclineGroupInvite</key><uri>https://example.invalid/group-invite</uri>" : "")}
                    {(notecards ? "<key>UpdateNotecardAgentInventory</key><uri>https://example.invalid/notecard</uri><key>UpdateNotecardTaskInventory</key><uri>https://example.invalid/task-note</uri>" : "")}
                    {(settingsInventory ? "<key>UpdateSettingsAgentInventory</key><uri>https://example.invalid/settings-agent</uri>" : "")}
                    {(settingsInventory && settingsTaskGranted ? "<key>UpdateSettingsTaskInventory</key><uri>https://example.invalid/settings-task</uri>" : "")}
                    {(materials ? "<key>UpdateMaterialAgentInventory</key><uri>https://example.invalid/material-agent</uri>" : "")}
                    {(materials && materialsTaskGranted ? "<key>UpdateMaterialTaskInventory</key><uri>https://example.invalid/material-task</uri>" : "")}</map></llsd>
                    """))
                : ais(request, ct)));
            await using var client = new SecondLifeClient(new SessionServices(
                (_, _, _, _) => Task.FromResult(login ?? GridFixture.Login()), http.GrantSeedAsync, _ => simulator, time ?? new ManualClock(), http));

            try
            {
                var connecting = client.ConnectAsync("Fixture", "fixture-password", cancellationToken: token);
                var opener = await simulator.ExpectAsync(MessageId.UseCircuitCode, token);
                simulator.Ack(100, opener.Sequence);
                await simulator.ExpectAsync(MessageId.CompleteAgentMovement, token);
                simulator.Send(MessageId.RegionHandshake, 101, new byte[207]);
                var reply = await simulator.ExpectAsync(MessageId.RegionHandshakeReply, token);
                simulator.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent));
                simulator.Ack(103, reply.Sequence);
                await connecting.WaitAsync(token);

                await exercise(client, token);
            }
            finally
            {
                simulator.ClosePeer();
            }
        }

        private static string ManagementItemPath(Guid id)
        {
            return $"/ais/item/{id:D}";
        }

        private static string ManagementFolderPath(Guid id)
        {
            return $"/ais/category/{id:D}/children";
        }

        private static HttpResponseMessage ManagementOrdinaryFolder(HttpRequestMessage request, bool link = false)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("?depth=0", request.RequestUri!.Query);
            if (request.RequestUri.AbsolutePath == ManagementFolderPath(s_managementRoot))
            {
                return ManagementFolder(s_managementRoot, Guid.Empty, 8);
            }

            Assert.Equal(ManagementFolderPath(s_managementFolder), request.RequestUri.AbsolutePath);
            return ManagementFolder(s_managementFolder, s_managementRoot, -1, link);
        }

        private static HttpResponseMessage ManagementFolder(Guid id, Guid parentId, int type, bool link = false)
        {
            var links = link ? $"<key>{s_managementLink:D}</key><map>{ManagementLinkFields()}</map>" : "";
            return GridFixture.Ok($"""
                <llsd><map><key>category_id</key><uuid>{id:D}</uuid><key>parent_id</key><uuid>{parentId:D}</uuid>
                <key>name</key><string>Folder</string><key>type_default</key><integer>{type}</integer><key>version</key><integer>1</integer>
                <key>_embedded</key><map><key>categories</key><map/><key>items</key><map/><key>links</key><map>{links}</map></map>
                </map></llsd>
                """);
        }

        private static HttpResponseMessage ManagementItem(
            string name,
            string description,
            Guid? itemId = null,
            uint? ownerMask = null,
            uint? nextOwnerMask = null)
        {
            var permissions = ownerMask is null && nextOwnerMask is null
                ? string.Empty
                : $"""
                <key>permissions</key><map>
                <key>creator_id</key><uuid>{GridFixture.Agent:D}</uuid>
                <key>owner_id</key><uuid>{GridFixture.Agent:D}</uuid>
                <key>base_mask</key><integer>2147483647</integer>
                <key>group_mask</key><integer>0</integer>
                <key>everyone_mask</key><integer>0</integer>
                <key>owner_mask</key><integer>{ownerMask ?? 2147483647}</integer>
                <key>next_owner_mask</key><integer>{nextOwnerMask ?? 0}</integer>
                </map>
                """;
            return GridFixture.Ok($"""
            <llsd><map><key>item_id</key><uuid>{itemId ?? s_managementItem:D}</uuid><key>parent_id</key><uuid>{s_managementFolder:D}</uuid>
            <key>type</key><string>clothing</string><key>inv_type</key><string>wearable</string>
            <key>name</key><string>{name}</string><key>desc</key><string>{description}</string>{permissions}</map></llsd>
            """);
        }

        private static string ManagementLinkFields()
        {
            return $"""
            <key>item_id</key><uuid>{s_managementLink:D}</uuid><key>parent_id</key><uuid>{s_managementFolder:D}</uuid>
            <key>type</key><string>link</string><key>linked_id</key><uuid>{s_managementItem:D}</uuid>
            <key>name</key><string>Target</string><key>desc</key><string>Link description</string>
            """;
        }
    }
}
