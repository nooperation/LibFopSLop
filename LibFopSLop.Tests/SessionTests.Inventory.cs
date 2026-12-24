using System.Buffers.Binary;
using System.Numerics;
using System.Threading.Channels;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        private static readonly Guid s_root = new("19727318-2cbb-4cc4-a96d-8b741470eaac");
        private static readonly Guid s_cof = new("7e5e6e8f-6935-44e7-bae6-65977f0c1a32");
        private static readonly Guid s_link = new("5cec6cee-234b-428f-a38c-506e3474e242");
        private static readonly Guid s_target = new("8d8fda54-9f7b-4ea2-a4f3-07d96743c8f3");
        private static readonly Guid s_libraryOwner = new("ba2a564a-f0f1-4b82-9c61-b7520bfcd09f");

        [Fact]
        public void LibraryFolderContentsRetainItemsWithUnsignedPermissionMasks()
        {
            var document = XDocument.Parse($"""
                <llsd><map>{FolderFields(s_root, Guid.Empty, "Objects", 6, 12)}
                <key>_embedded</key><map>
                    <key>categories</key><map/><key>links</key><map/>
                    <key>items</key><map><key>{s_target:D}</key><map>
                        <key>item_id</key><uuid>{s_target:D}</uuid><key>parent_id</key><uuid>{s_root:D}</uuid>
                        <key>name</key><string>Library object</string><key>type</key><string>object</string>
                        <key>permissions</key><map><key>base_mask</key><integer>4294967295</integer></map>
                    </map></map>
                </map></map></llsd>
                """);

            var contents = InventoryAis.ReadContents(LlsdXml.Read(document), s_root, currentOutfit: false);

            Assert.Equal(new InventoryFolder(s_root, Guid.Empty, "Objects", 6, 12), contents.Folder);
            Assert.Equal(
                new InventoryItem(s_target, s_root, "Library object", string.Empty, 6, null, null)
                {
                    BaseMask = uint.MaxValue,
                },
                Assert.Single(contents.Items));
            Assert.Empty(contents.Folders);
            Assert.Empty(contents.Links);
        }

        [Fact]
        public void RecursiveAisFolderContentsExposeNestedDescendants()
        {
            var child = new Guid("19727318-2cbb-4cc4-a96d-8b741470eab0");
            var nestedItem = new Guid("19727318-2cbb-4cc4-a96d-8b741470eab1");
            var document = XDocument.Parse($"""
                <llsd><map>{FolderFields(s_root, Guid.Empty, "Objects", 6, 12)}
                <key>_embedded</key><map>
                    <key>categories</key><map><key>{child:D}</key><map>
                        {FolderFields(child, s_root, "Nested", -1, 3)}
                    </map></map>
                    <key>items</key><map><key>{nestedItem:D}</key><map>
                        <key>item_id</key><uuid>{nestedItem:D}</uuid><key>parent_id</key><uuid>{child:D}</uuid>
                        <key>name</key><string>Nested item</string><key>type</key><string>object</string>
                        <key>inv_type</key><string>object</string>
                    </map></map>
                    <key>links</key><map/>
                </map></map></llsd>
                """);

            var contents = InventoryAis.ReadContents(LlsdXml.Read(document), s_root, currentOutfit: false);

            Assert.Equal(child, Assert.Single(contents.Folders).Id);
            Assert.Equal(child, Assert.Single(contents.Items).ParentId);
        }

        [Fact]
        public void RecursiveAisFolderContentsReadEachCategorysOwnEmbeddedLevel()
        {
            // The live AIS nests a category's descendants in that category's _embedded map (llaisapi.cpp
            // AISUpdate::parseCategory), two levels down here
            var child = new Guid("29727318-2cbb-4cc4-a96d-8b741470eab0");
            var grandchild = new Guid("29727318-2cbb-4cc4-a96d-8b741470eab2");
            var nestedItem = new Guid("29727318-2cbb-4cc4-a96d-8b741470eab1");
            var deepItem = new Guid("29727318-2cbb-4cc4-a96d-8b741470eab3");
            var document = XDocument.Parse($"""
                <llsd><map>{FolderFields(s_root, Guid.Empty, "#RLV", -1, 12)}
                <key>_embedded</key><map>
                    <key>categories</key><map><key>{child:D}</key><map>
                        {FolderFields(child, s_root, "Cuffs", -1, 3)}
                        <key>_embedded</key><map>
                            <key>categories</key><map><key>{grandchild:D}</key><map>
                                {FolderFields(grandchild, child, ".(skull)", -1, 1)}
                                <key>_embedded</key><map><key>items</key><map><key>{deepItem:D}</key><map>
                                    <key>item_id</key><uuid>{deepItem:D}</uuid><key>parent_id</key><uuid>{grandchild:D}</uuid>
                                    <key>name</key><string>Hat</string><key>type</key><string>object</string>
                                    <key>inv_type</key><string>object</string>
                                </map></map></map>
                            </map></map>
                            <key>items</key><map><key>{nestedItem:D}</key><map>
                                <key>item_id</key><uuid>{nestedItem:D}</uuid><key>parent_id</key><uuid>{child:D}</uuid>
                                <key>name</key><string>Cuff</string><key>type</key><string>object</string>
                                <key>inv_type</key><string>object</string>
                            </map></map>
                        </map>
                    </map></map>
                </map></map></llsd>
                """);

            var contents = InventoryAis.ReadContents(LlsdXml.Read(document), s_root, currentOutfit: false);

            Assert.Equal([child, grandchild], contents.Folders.Select(folder => folder.Id).Order().ToArray());
            Assert.Equal([nestedItem, deepItem], contents.Items.Select(item => item.Id).Order().ToArray());
        }

        [Fact]
        public async Task InventoryLoginRequestsAndParsesFolderSkeleton()
        {
            using var deadline = Watchdog();
            var gestureItem = Guid.NewGuid();
            var gestureAsset = Guid.NewGuid();
            using var http = new GridHttp(new StubHttpHandler(async (request, token) =>
            {
                var xml = XElement.Parse(await request.Content!.ReadAsStringAsync(token));
                var options = xml.Descendants("member").Single(member => member.Element("name")?.Value == "options");
                Assert.Contains(options.Descendants("string"), element => element.Value == "inventory-root");
                Assert.Contains(options.Descendants("string"), element => element.Value == "inventory-skeleton");
                Assert.Contains(options.Descendants("string"), element => element.Value == "inventory-skel-lib");
                Assert.Contains(options.Descendants("string"), element => element.Value == "inventory-lib-owner");
                Assert.Contains(options.Descendants("string"), element => element.Value == "gestures");
                Assert.Contains(options.Descendants("string"), element => element.Value == "event_categories");
                Assert.Contains(options.Descendants("string"), element => element.Value == "event_notifications");
                Assert.Contains(options.Descendants("string"), element => element.Value == "classified_categories");
                var response = XElement.Parse(GridFixture.LoginResponse());
                var loginTables = XElement.Parse("""
                    <root>
                    <member><name>event_categories</name><value><array><data><value><struct>
                    <member><name>category_id</name><value><int>1</int></value></member>
                    <member><name>category_name</name><value><string>Arts</string></value></member>
                    </struct></value></data></array></value></member>
                    <member><name>classified_categories</name><value><array><data><value><struct>
                    <member><name>category_id</name><value><int>7</int></value></member>
                    <member><name>category_name</name><value><string>Music</string></value></member>
                    </struct></value></data></array></value></member>
                    <member><name>event_notifications</name><value><array><data><value><struct>
                    <member><name>event_id</name><value><int>42</int></value></member>
                    <member><name>event_name</name><value><string>Fixture Event</string></value></member>
                    <member><name>event_date</name><value><string>2026-11-29 12:00</string></value></member>
                    <member><name>event_date_ut</name><value><int>1796059200</int></value></member>
                    </struct></value></data></array></value></member>
                    </root>
                    """);
                response.Descendants("struct").First().Add(loginTables.Elements());
                response.Descendants("struct").First().Add(XElement.Parse($"""
                    <member><name>gestures</name><value><array><data><value><struct>
                    <member><name>item_id</name><value><string>{gestureItem:D}</string></value></member>
                    <member><name>asset_id</name><value><string>{gestureAsset:D}</string></value></member>
                    </struct></value><value><struct>
                    <member><name>item_id</name><value><string>{Guid.Empty:D}</string></value></member>
                    <member><name>asset_id</name><value><string>{Guid.Empty:D}</string></value></member>
                    </struct></value></data></array></value></member>
                    """));
                response.Descendants("struct").First().Add(XElement.Parse($"""
                    <member><name>inventory-root</name><value><array><data><value><struct>
                    <member><name>folder_id</name><value><string>{s_root:D}</string></value></member>
                    </struct></value></data></array></value></member>
                    """), XElement.Parse($"""
                    <member><name>inventory-lib-owner</name><value><array><data><value><struct>
                    <member><name>agent_id</name><value><string>{s_libraryOwner:D}</string></value></member>
                    </struct></value></data></array></value></member>
                    """), XElement.Parse($"""
                    <member><name>inventory-skeleton</name><value><array><data><value><struct>
                    <member><name>folder_id</name><value><string>{s_cof:D}</string></value></member>
                    <member><name>parent_id</name><value><string>{s_root:D}</string></value></member>
                    <member><name>type_default</name><value><int>46</int></value></member>
                    <member><name>name</name><value><string>Localized outfit name</string></value></member>
                    <member><name>version</name><value><int>11</int></value></member>
                    </struct></value></data></array></value></member>
                    """));
                return GridFixture.Ok(response.ToString());
            }));

            var login = await http.LoginAsync("Fixture", "fixture-password", "last", deadline.Token);

            Assert.NotNull(login.Inventory);
            Assert.Equal(s_root, login.Inventory.RootId);
            Assert.Equal(new LoginInventoryFolder(s_cof, s_root, "Localized outfit name", 46, 11), Assert.Single(login.Inventory.Folders));
            Assert.Null(login.Library);
            Assert.Equal(s_libraryOwner, login.LibraryOwnerId);
            // Null gesture ids are ignored; the valid row carries both ids as the viewer expects.
            Assert.Equal(new LoginGesture(gestureItem, gestureAsset), Assert.Single(login.Gestures!));
            Assert.Equal(new LoginEventCategory(1, "Arts"), Assert.Single(login.EventCategories!));
            Assert.Equal(new LoginClassifiedCategory(7, "Music"), Assert.Single(login.ClassifiedCategories!));
            Assert.Equal(new LoginEventNotification(42, "Fixture Event", "2026-11-29 12:00", 1796059200),
                Assert.Single(login.EventNotifications!));
        }

        [Fact]
        public async Task InventoryFolderWritesReadBackCanonicalStateAndRejectSystemRenames()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var folderName = "Scratch";
            var created = false;
            var writes = 0;
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                var uri = request.RequestUri!;
                if (uri == GridFixture.Seed)
                {
                    return GridFixture.Ok("<llsd><map><key>InventoryAPIv3</key><uri>https://example.invalid/ais</uri></map></llsd>");
                }

                if (request.Method == HttpMethod.Get)
                {
                    Assert.Equal("?depth=0", uri.Query);
                    if (uri.AbsolutePath == $"/ais/category/{s_root:D}/children")
                    {
                        var children = created ? $"<key>{s_target:D}</key><map>{FolderFields(s_target, s_root, folderName, -1, 7)}</map>" : "";
                        return GridFixture.Ok(FolderContents(s_root, Guid.Empty, "Root", 8, 30, children));
                    }

                    Assert.Equal($"/ais/category/{s_target:D}/children", uri.AbsolutePath);
                    return GridFixture.Ok(FolderContents(s_target, s_root, folderName, -1, 7));
                }

                writes++;
                var body = XElement.Parse(await request.Content!.ReadAsStringAsync(ct));
                if (request.Method == HttpMethod.Post)
                {
                    Assert.Equal($"/ais/category/{s_root:D}", uri.AbsolutePath);
                    Assert.StartsWith("?tid=", uri.Query);
                    Assert.True(Guid.TryParseExact(uri.Query[5..], "D", out _));
                    Assert.Equal(new[] { "categories", "category_id", "parent_id", "type_default", "name" }, body.Descendants("key").Select(node => node.Value));
                    Assert.Equal("Scratch", body.Descendants("string").Single().Value);
                    created = true;
                    return GridFixture.Ok($"<llsd><map><key>_created_categories</key><array><uuid>{s_target:D}</uuid></array></map></llsd>");
                }

                Assert.Equal(HttpMethod.Patch, request.Method);
                Assert.Equal($"/ais/category/{s_target:D}", uri.AbsolutePath);
                Assert.Equal("name", body.Descendants("key").Single().Value);
                folderName = body.Descendants("string").Single().Value;
                return GridFixture.Ok("<llsd><map/></llsd>");
            }));
            var simulator = new SimulatorFixture();
            await using var client = new SecondLifeClient(new SessionServices(
                (_, _, _, _) => Task.FromResult(GridFixture.Login()), http.GrantSeedAsync, _ => simulator, new ManualClock(), http));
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

                await Assert.ThrowsAsync<InvalidOperationException>(() => client.Inventory.RenameFolderAsync(s_root, "Other", token));
                Assert.Equal(0, writes);
                Assert.Equal(new InventoryFolder(s_target, s_root, "Scratch", -1, 7), await client.Inventory.CreateFolderAsync(s_root, "Scratch", token));
                Assert.Equal(new InventoryFolder(s_target, s_root, "Updated", -1, 7), await client.Inventory.RenameFolderAsync(s_target, "Updated", token));
                Assert.Equal(2, writes);
            }
            finally
            {
                simulator.ClosePeer();
            }
        }

        private static string FolderContents(Guid id, Guid parent, string name, int type, int version, string children = "")
        {
            return $"""
            <llsd><map>{FolderFields(id, parent, name, type, version)}
            <key>_embedded</key><map><key>categories</key><map>{children}</map><key>items</key><map/><key>links</key><map/></map></map></llsd>
            """;
        }

        private static string FolderFields(Guid id, Guid parent, string name, int type, int version)
        {
            return $"""
            <key>category_id</key><uuid>{id:D}</uuid><key>parent_id</key><uuid>{parent:D}</uuid>
            <key>type_default</key><integer>{type}</integer><key>name</key><string>{name}</string><key>version</key><integer>{version}</integer>
            """;
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, false)]
        [InlineData(false, true)]
        public async Task InventoryBakeRequiresAcceptanceAndMatchingSelfAppearance(bool early, bool versionMismatch)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var posts = Channel.CreateUnbounded<TaskCompletionSource<string>>();
            var bakeVersions = new List<int>();
            var clock = new ManualClock();
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                switch (request.RequestUri!.AbsolutePath)
                {
                    case "/ais/category/current/links":
                        Assert.Equal(HttpMethod.Get, request.Method);
                        return GridFixture.Ok(OutfitContents());
                    case "/bake":
                        Assert.Equal(HttpMethod.Post, request.Method);
                        var body = XElement.Parse(await request.Content!.ReadAsStringAsync(ct));
                        Assert.Equal("cof_version", body.Descendants("key").Single().Value);
                        lock (bakeVersions)
                        {
                            bakeVersions.Add(int.Parse(body.Descendants("integer").Single().Value, System.Globalization.CultureInfo.InvariantCulture));
                        }

                        var response = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                        await posts.Writer.WriteAsync(response, ct);
                        return GridFixture.Ok(await response.Task.WaitAsync(ct));
                    default:
                        Assert.Equal(GridFixture.Seed, request.RequestUri);
                        return GridFixture.Ok("""
                            <llsd><map><key>InventoryAPIv3</key><uri>https://example.invalid/ais</uri>
                            <key>UpdateAvatarAppearance</key><uri>https://example.invalid/bake</uri></map></llsd>
                            """);
                }
            }));
            var simulator = new SimulatorFixture();
            var login = new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode, GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
            {
                Inventory = new LoginInventory(s_root, [new LoginInventoryFolder(s_cof, s_root, "Current", 46, 11)]),
            };
            await using var client = new SecondLifeClient(new SessionServices((_, _, _, _) => Task.FromResult(login), http.GrantSeedAsync, _ => simulator, clock, http));
            await using var events = client.ReadEventsAsync(token).GetAsyncEnumerator();
            try
            {
                var connecting = client.ConnectAsync("Fixture", "fixture-password", cancellationToken: token);
                var opener = await simulator.ExpectAsync(MessageId.UseCircuitCode, token);
                simulator.Ack(100, opener.Sequence);
                await simulator.ExpectAsync(MessageId.CompleteAgentMovement, token);
                var handshake = new byte[251];
                handshake[234] = 1;
                handshake[243] = 1;
                simulator.Send(MessageId.RegionHandshake, 101, handshake);
                var reply = await simulator.ExpectAsync(MessageId.RegionHandshakeReply, token);
                Assert.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(reply.Body.AsSpan(32)));
                simulator.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent));
                simulator.Ack(103, reply.Sequence);
                await connecting.WaitAsync(token);

                var outfit = await client.Appearance.FetchCurrentOutfitAsync(token);
                Assert.Equal(42, outfit.Folder.Version);
                var link = Assert.Single(outfit.Links);
                Assert.Equal((s_link, s_target), (link.Id, link.TargetId));
                Assert.Equal(s_target, link.Item?.Id);
                Assert.False(posts.Reader.TryRead(out _));

                simulator.Send(MessageId.AvatarAppearance, 104, AppearanceBody(GridFixture.Agent, 41));
                simulator.Send(MessageId.AvatarAppearance, 105, AppearanceBody(GridFixture.Session, 500));
                if (early)
                {
                    simulator.Send(MessageId.AvatarAppearance, 106, AppearanceBody(GridFixture.Agent, 42));
                }

                simulator.Send(MessageId.ObjectUpdate, 107, OutfitAvatarObject());
                if (early == true)
                {
                    // The simulator already confirmed this COF version, so the viewer does not bake again.
                    var current = await ExpectEventAsync<OutfitInitializationEvent>(events, _ => true);
                    Assert.Equal(new OutfitInitializationEvent(OutfitInitializationStage.AlreadyCurrent, 42), current);
                    Assert.False(posts.Reader.TryRead(out _));
                    return;
                }

                var post = await posts.Reader.ReadAsync(token);
                if (versionMismatch)
                {
                    post.SetResult("<llsd><map><key>success</key><boolean>false</boolean><key>expected</key><integer>43</integer></map></llsd>");
                    // The viewer forces an avatar-textures request, waits 2^n-1 seconds and retries the expected version.
                    var textures = await simulator.ExpectAsync(MessageId.GenericMessage, token);
                    Assert.True(SimMessages.TryReadGenericMessage(textures.Body, out var generic));
                    Assert.Equal("avatartexturesrequest", generic.Method);
                    Assert.Equal(GridFixture.Agent.ToString("D"), Assert.Single(generic.Parameters));
                    while (clock.HasOneShotTimer(TimeSpan.FromSeconds(1)) == false)
                    {
                        token.ThrowIfCancellationRequested();
                        await Task.Yield();
                    }

                    clock.Advance(TimeSpan.FromSeconds(1));
                    var retry = await posts.Reader.ReadAsync(token);
                    retry.SetResult("<llsd><map><key>success</key><boolean>true</boolean></map></llsd>");
                    var accepted = await ExpectEventAsync<OutfitInitializationEvent>(events, _ => true);
                    Assert.Equal(new OutfitInitializationEvent(OutfitInitializationStage.BakeAccepted, 43), accepted);
                    Assert.Equal(new[] { 42, 43 }, bakeVersions);
                    return;
                }

                post.SetResult("<llsd><map><key>success</key><boolean>true</boolean></map></llsd>");
                Assert.Equal(new OutfitInitializationEvent(OutfitInitializationStage.BakeAccepted, 42), await ExpectEventAsync<OutfitInitializationEvent>(events, _ => true));
                if (early == false)
                {
                    simulator.Send(MessageId.AvatarAppearance, 108, AppearanceBody(GridFixture.Agent, 42));
                }

                Assert.Equal(new OutfitInitializationEvent(OutfitInitializationStage.SimulatorConfirmed, 42), await ExpectEventAsync<OutfitInitializationEvent>(events, _ => true));
                Assert.Equal(42, client.Appearance.Self!.CofVersion);
                Assert.Equal(1, client.Appearance.Self.AppearanceVersion);
            }
            finally
            {
                simulator.ClosePeer();
            }
        }

        private static string OutfitContents()
        {
            return $"""
            <llsd><map>
            <key>category_id</key><uuid>{s_cof:D}</uuid><key>parent_id</key><uuid>{s_root:D}</uuid>
            <key>type_default</key><integer>46</integer><key>name</key><string>Current</string><key>version</key><integer>42</integer>
            <key>_embedded</key><map><key>links</key><map><key>{s_link:D}</key><map>
            <key>item_id</key><uuid>{s_link:D}</uuid><key>parent_id</key><uuid>{s_cof:D}</uuid>
            <key>type</key><string>link</string><key>linked_id</key><uuid>{s_target:D}</uuid>
            <key>name</key><string>Shirt link</string><key>desc</key><string>@400</string>
            <key>_embedded</key><map><key>item</key><map><key>item_id</key><uuid>{s_target:D}</uuid>
            <key>parent_id</key><uuid>{s_root:D}</uuid><key>name</key><string>Shirt</string></map></map>
            </map></map></map></map></llsd>
            """;
        }

        private static byte[] OutfitAvatarObject()
        {
            var body = new byte[240];
            BinaryPrimitives.WriteUInt64LittleEndian(body, GridFixture.RegionHandle);
            body[10] = 1;
            body[11] = 42;
            GridFixture.Agent.TryWriteBytes(body.AsSpan(16), bigEndian: true, out _);
            body[36] = 47;
            body[51] = 76;
            return body;
        }

        private static byte[] AppearanceBody(Guid agent, int version, Vector3? hover = null, (Guid Item, byte Point)? attachment = null,
            byte appearanceVersion = 1, byte parameterCount = 2)
        {
            var body = new List<byte>();
            body.AddRange(agent.ToByteArray(bigEndian: true));
            body.Add(0);    // IsTrial
            body.Add(1);    // TextureEntry is Variable 2: a two-byte length prefix and one placeholder byte
            body.Add(0);
            body.Add(0x7F);
            body.Add(parameterCount);
            for (var parameter = 0; parameter < parameterCount; parameter++)
            {
                body.Add((byte)(parameter + 1));
            }

            body.Add(1);    // AppearanceData rows
            body.Add(appearanceVersion);
            var cofVersion = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(cofVersion, version);
            body.AddRange(cofVersion);
            body.AddRange(new byte[sizeof(uint)]);    // Flags
            var offset = hover ?? Vector3.Zero;
            body.Add(1);    // AppearanceHover rows
            foreach (var component in new[] { offset.X, offset.Y, offset.Z })
            {
                var value = new byte[sizeof(float)];
                BinaryPrimitives.WriteSingleLittleEndian(value, component);
                body.AddRange(value);
            }

            if (attachment is { } row)
            {
                body.Add(1);    // AttachmentBlock rows
                body.AddRange(row.Item.ToByteArray(bigEndian: true));
                body.Add(row.Point);
            }

            return body.ToArray();
        }
    }
}
