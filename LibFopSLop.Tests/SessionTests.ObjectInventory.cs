using System.Numerics;
using System.Text;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData("lsltext", 10)]
        [InlineData("lslbyte", 11)]
        public void ObjectInventoryPreservesScriptMetadataAndRuntimeState(string assetType, int expectedType)
        {
            var item = TaskInventoryItemXml(s_objectId, assetType);
            var value = LlsdXml.Read(XDocument.Parse($"<llsd><map><key>inventory_serial</key><integer>65535</integer><key>contents</key><array>{item}</array></map></llsd>"));
            var snapshot = ObjectInventory.Read(value, s_objectId);
            Assert.Equal(-1, snapshot.Serial);
            var script = Assert.Single(snapshot.Items);
            Assert.Equal(s_objectId, script.Details.Item.ParentId);
            Assert.Equal("Script", script.Details.Item.Name);
            Assert.Equal("Description", script.Details.Item.Description);
            Assert.Equal(expectedType, script.Details.Item.AssetType);
            Assert.Equal(10, script.Details.Item.InventoryType);
            Assert.Equal(17, script.Details.Item.Flags);
            Assert.Equal(GridFixture.Agent, script.Details.OwnerId);
            Assert.Equal(uint.MaxValue, script.Details.OwnerMask);
            Assert.True(script.Running);
            Assert.False(script.Faulted);
            Assert.Equal("mono", script.Runtime);
        }

        [Fact]
        public void ObjectInventoryMissingScriptStateRemainsUnknown()
        {
            var map = InventoryAis.Map(LlsdXml.Read(XDocument.Parse($"<llsd>{TaskInventoryItemXml(s_objectId, "lsltext")}</llsd>")));
            var fields = map.Entries.ToDictionary();
            fields.Remove("running");
            fields.Remove("faulted");
            fields.Remove("script");
            var contents = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["inventory_serial"] = new LlsdXml.Scalar<int>(1),
                ["contents"] = new LlsdXml.Array([new LlsdXml.Map(fields)]),
            });
            var script = Assert.Single(ObjectInventory.Read(contents, s_objectId).Items);
            Assert.Null(script.Running);
            Assert.Null(script.Faulted);
            Assert.Null(script.Runtime);
        }

        [Theory]
        [InlineData("duplicate")]
        [InlineData("parent")]
        [InlineData("serial")]
        [InlineData("boolean")]
        [InlineData("runtime")]
        public void ObjectInventoryRejectsMalformedOrMismatchedContents(string invalid)
        {
            var parent = invalid == "parent" ? GridFixture.Agent : s_objectId;
            var item = TaskInventoryItemXml(parent, "lsltext");
            if (invalid == "duplicate")
            {
                item += item;
            }
            if (invalid == "boolean")
            {
                item = item.Replace("<boolean>true</boolean>", "<integer>1</integer>");
            }
            if (invalid == "runtime")
            {
                item = item.Replace("<string>mono</string>", "<integer>1</integer>");
            }

            var serial = invalid == "serial" ? "65536" : "1";
            var value = LlsdXml.Read(XDocument.Parse($"<llsd><map><key>inventory_serial</key><integer>{serial}</integer><key>contents</key><array>{item}</array></map></llsd>"));
            Assert.Equal(GridErrorCode.InvalidCapabilityResponse, Assert.Throws<GridException>(() => ObjectInventory.Read(value, s_objectId)).Code);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ObjectInventoryReadsRequireFreshOwnershipButNotModifyPermission(bool owned)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var requests = 0;
            grid.TaskInventoryHandler = (request, _) =>
            {
                requests++;
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Null(request.Content);
                Assert.Equal($"?task_id={s_objectId:D}", request.RequestUri!.Query);
                return Task.FromResult(GridFixture.Ok("<llsd><map><key>inventory_serial</key><integer>0</integer><key>contents</key><array/></map></llsd>"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var reading = client.Objects.GetInventoryAsync(s_objectId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                Assert.Equal(0, requests);
                var owner = owned == true ? GridFixture.Agent : Guid.NewGuid();
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, owner, "Object", ownerMask: 0));
                if (owned == true)
                {
                    var inventory = await reading;
                    Assert.Empty(inventory.Items);
                    Assert.Equal(s_objectId, inventory.ObjectId);
                    Assert.Equal(1, requests);
                }
                else
                {
                    Assert.Equal("ObjectNotOwned", (await Assert.ThrowsAsync<ObjectException>(() => reading)).Code);
                    Assert.Equal(0, requests);
                }
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectInventoryConditionalReadSendsTheHeldSerialAndReusesTheCacheOn304()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var requests = 0;
            string? secondQuery = null;
            grid.TaskInventoryHandler = (request, _) =>
            {
                var count = Interlocked.Increment(ref requests);
                if (count == 1)
                {
                    Assert.Equal($"?task_id={s_objectId:D}", request.RequestUri!.Query);
                    return Task.FromResult(GridFixture.Ok(
                        "<llsd><map><key>inventory_serial</key><integer>5</integer><key>contents</key><array/></map></llsd>"));
                }

                secondQuery = request.RequestUri!.Query;
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotModified));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var first = await client.Objects.GetInventoryAsync(s_objectId, token);
                Assert.Equal(5, first.Serial);
                var second = await client.Objects.GetInventoryAsync(s_objectId, token);
                Assert.Equal($"?task_id={s_objectId:D}&inventory_serial=5", secondQuery);
                Assert.Equal(5, second.Serial);
                Assert.Same(first, second);
                Assert.Equal(2, requests);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectInventoryResponseBehindTheExpectedSerialRefetchesAfterTheDesyncDelay()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var requests = 0;
            var queries = new List<string>();
            grid.TaskInventoryHandler = (request, _) =>
            {
                var count = Interlocked.Increment(ref requests);
                queries.Add(request.RequestUri!.Query);
                var serial = count == 1 ? 2 : 1;
                var contents = count >= 3 ? TaskInventoryItemXml(s_objectId, "lsltext") : "";
                return Task.FromResult(GridFixture.Ok(
                    $"<llsd><map><key>inventory_serial</key><integer>{serial}</integer><key>contents</key><array>{contents}</array></map></llsd>"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var first = await client.Objects.GetInventoryAsync(s_objectId, token);
                Assert.Equal(2, first.Serial);
                var second = client.Objects.GetInventoryAsync(s_objectId, token);
                await WaitForAsync(() => grid.Clock.HasOneShotTimer(TimeSpan.FromSeconds(5)), token);
                grid.Clock.Advance(TimeSpan.FromSeconds(5));
                var refetched = await second;
                Assert.Equal(1, refetched.Serial);
                Assert.Equal(3, requests);
                Assert.Equal($"?task_id={s_objectId:D}&inventory_serial=2", queries[1]);
                Assert.Equal($"?task_id={s_objectId:D}&inventory_serial=1", queries[2]);
                Assert.Single(refetched.Items);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ReplyTaskInventoryWithTheCapabilityRefetchesAndPublishesTheInventory()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var requests = 0;
            grid.TaskInventoryHandler = (_, _) =>
            {
                Interlocked.Increment(ref requests);
                return Task.FromResult(GridFixture.Ok(
                    $"<llsd><map><key>inventory_serial</key><integer>7</integer><key>contents</key>" +
                    $"<array>{TaskInventoryItemXml(s_objectId, "lsltext")}</array></map></llsd>"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            using var inventoryChanges = client.Subscribe<ObjectInventoryChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var inventoryReader = inventoryChanges.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                grid.Simulator.Send(MessageId.ReplyTaskInventory, 105, ReplyTaskInventoryBody(s_objectId, 7, "inv.obj"));
                Assert.True(await inventoryReader.MoveNextAsync());
                var changed = inventoryReader.Current;
                Assert.Equal(s_objectId, changed.ObjectId);
                Assert.Equal("ReplyTaskInventory", changed.Reason);
                Assert.Equal(7, changed.Inventory.Serial);
                Assert.Single(changed.Inventory.Items);
                Assert.Equal(1, requests);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] ReplyTaskInventoryBody(Guid taskId, short serial, string filename)
        {
            var name = Encoding.UTF8.GetBytes(filename);
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write((byte)1);
            writer.Write(taskId.ToByteArray(bigEndian: true));
            writer.Write(serial);
            writer.Write(checked((byte)(name.Length + 1)));
            writer.Write(name);
            writer.Write((byte)0);
            return stream.ToArray();
        }

        private static async Task WaitForAsync(Func<bool> condition, CancellationToken token)
        {
            for (var attempt = 0; attempt < 200; attempt++)
            {
                if (condition() == true)
                {
                    return;
                }

                await Task.Delay(5, token);
            }

            throw new Xunit.Sdk.XunitException("The expected condition was not reached.");
        }

        private static string TaskInventoryItemXml(Guid parent, string assetType, Guid? owner = null,
            uint ownerMask = uint.MaxValue, uint groupMask = 0, uint everyoneMask = 0, Guid? group = null,
            bool groupOwned = false, Guid? assetId = null)
        {
            var ownerId = owner ?? GridFixture.Agent;
            var assetXml = assetId is { } asset ? $"<key>asset_id</key><uuid>{asset:D}</uuid>" : "";
            var groupXml = groupOwned == true ? "<key>is_owner_group</key><boolean>true</boolean>" : "";
            var groupIdXml = group is { } groupId ? $"<key>group_id</key><uuid>{groupId:D}</uuid>" : "";
            var groupMaskXml = groupMask != 0 ? $"<key>group_mask</key>{PermissionMaskXml(groupMask)}" : "";
            var everyoneMaskXml = everyoneMask != 0 ? $"<key>everyone_mask</key>{PermissionMaskXml(everyoneMask)}" : "";
            return $"""
                <map><key>item_id</key><uuid>12340000-0000-0000-0000-000000000001</uuid>
                <key>parent_id</key><uuid>{parent:D}</uuid><key>name</key><string>Script</string>
                <key>desc</key><string>Description</string><key>type</key><string>{assetType}</string>
                <key>inv_type</key><string>script</string><key>flags</key><integer>17</integer>{assetXml}
                <key>permissions</key><map><key>owner_id</key><uuid>{ownerId:D}</uuid>
                {groupIdXml}<key>owner_mask</key>{PermissionMaskXml(ownerMask)}
                {groupMaskXml}{everyoneMaskXml}{groupXml}</map>
                <key>running</key><boolean>true</boolean><key>faulted</key><boolean>false</boolean>
                <key>script</key><map><key>runtime</key><string>mono</string></map></map>
                """;
        }

        private static string PermissionMaskXml(uint value)
        {
            Span<byte> bytes = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            return $"<binary>{Convert.ToBase64String(bytes)}</binary>";
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ObjectScriptCreationPostsOnceAndRequiresNewInventoryReadback(bool accepted)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var reads = 0;
            var posts = 0;
            grid.TaskInventoryHandler = (_, _) =>
            {
                var contents = ++reads >= 3 ? TaskInventoryItemXml(s_objectId, "lsltext") : "";
                return Task.FromResult(GridFixture.Ok($"<llsd><map><key>inventory_serial</key><integer>1</integer><key>contents</key><array>{contents}</array></map></llsd>"));
            };
            grid.TaskCreateHandler = async (request, ct) =>
            {
                posts++;
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType!.MediaType);
                var body = InventoryAis.Map(LlsdXml.Read(XDocument.Parse(await request.Content.ReadAsStringAsync(ct))));
                Assert.Equal(s_objectId, InventoryAis.Id(body, "object_id"));
                Assert.Equal(10, InventoryAis.Number(body, "asset_type"));
                Assert.Equal(10, InventoryAis.Number(body, "inventory_type"));
                Assert.Equal(0, InventoryAis.Number(body, "sub_type"));
                var parameters = InventoryAis.Map(InventoryAis.Field(body, "params"));
                Assert.False(Assert.IsType<LlsdXml.Scalar<bool>>(InventoryAis.Field(parameters, "enabled")).Data);
                Assert.Equal("mono", Assert.IsType<LlsdXml.Scalar<string>>(InventoryAis.Field(parameters, "vm")).Data);
                var permissions = InventoryAis.Map(InventoryAis.Field(body, "permissions"));
                Assert.Equal(0x7fffffff, InventoryAis.Number(permissions, "base"));
                Assert.Equal(0, InventoryAis.Number(permissions, "everyone"));
                Assert.Equal(0, InventoryAis.Number(permissions, "group"));
                var success = accepted == true ? "true" : "false";
                var message = accepted == true ? "" : "<key>message</key><string>Server says no</string>";
                return GridFixture.Ok($"<llsd><map><key>success</key><boolean>{success}</boolean>{message}<key>item_id</key><uuid>12340000-0000-0000-0000-000000000001</uuid></map></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var creating = client.Objects.CreateScriptAsync(s_objectId, "Script", "Description", cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                if (accepted == false)
                {
                    var rejection = await Assert.ThrowsAsync<ObjectException>(() => creating);
                    Assert.Equal("ObjectScriptCreationRejected", rejection.Code);
                    Assert.Equal("Server says no", rejection.Detail);
                    Assert.Equal(1, reads);
                }

                else
                {
                    while (grid.Clock.HasOneShotTimer(TimeSpan.FromMilliseconds(200)) == false)
                    {
                        token.ThrowIfCancellationRequested();
                        await Task.Yield();
                    }

                    Assert.False(creating.IsCompleted);
                    grid.Clock.Advance(TimeSpan.FromMilliseconds(200));
                    Assert.Equal("Script", (await creating).Details.Item.Name);
                    Assert.Equal(3, reads);
                }

                Assert.Equal(1, posts);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
