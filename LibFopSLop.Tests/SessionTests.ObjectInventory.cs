using System.Numerics;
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

        private static string TaskInventoryItemXml(Guid parent, string assetType)
        {
            return $"""
                <map><key>item_id</key><uuid>12340000-0000-0000-0000-000000000001</uuid>
                <key>parent_id</key><uuid>{parent:D}</uuid><key>name</key><string>Script</string>
                <key>desc</key><string>Description</string><key>type</key><string>{assetType}</string>
                <key>inv_type</key><string>script</string><key>flags</key><integer>17</integer>
                <key>permissions</key><map><key>owner_id</key><uuid>{GridFixture.Agent:D}</uuid>
                <key>owner_mask</key><binary>/////w==</binary></map>
                <key>running</key><boolean>true</boolean><key>faulted</key><boolean>false</boolean>
                <key>script</key><map><key>runtime</key><string>mono</string></map></map>
                """;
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
                return GridFixture.Ok($"<llsd><map><key>success</key><boolean>{success}</boolean><key>item_id</key><uuid>12340000-0000-0000-0000-000000000001</uuid></map></llsd>");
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
                    Assert.Equal("ObjectScriptCreationRejected", (await Assert.ThrowsAsync<ObjectException>(() => creating)).Code);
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
