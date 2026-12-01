using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ObjectScriptUploadUsesCompilerAndRunningRepliesWhenInventoryAssetIsStale(bool compiled)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = new Guid("12340000-0000-0000-0000-000000000001");
            var previousAsset = new Guid("12340000-0000-0000-0000-000000000002");
            var uploadedAsset = new Guid("12340000-0000-0000-0000-000000000003");
            var reads = 0;
            var posts = 0;
            grid.TaskInventoryHandler = (_, _) =>
            {
                reads++;
                var item = TaskInventoryItemXml(s_objectId, "lsltext").Replace("<key>parent_id</key>", $"<key>asset_id</key><uuid>{previousAsset:D}</uuid><key>parent_id</key>");
                return Task.FromResult(GridFixture.Ok($"<llsd><map><key>inventory_serial</key><integer>1</integer><key>contents</key><array>{item}</array></map></llsd>"));
            };
            grid.ScriptUploadHandler = (request, _) =>
            {
                posts++;
                if (request.RequestUri!.AbsolutePath == "/script-update")
                {
                    return Task.FromResult(GridFixture.Ok("<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/script-uploader</uri></map></llsd>"));
                }

                var flag = compiled == true ? "true" : "false";
                var errors = compiled == true ? "" : "<string>Syntax error</string>";
                return Task.FromResult(GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>compiled</key><boolean>{flag}</boolean><key>new_asset</key><uuid>{uploadedAsset:D}</uuid><key>errors</key><array>{errors}</array></map></llsd>"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, _ => true);
                var uploading = client.Objects.UploadScriptAsync(s_objectId, itemId, "default { state_entry() {} }", running: true, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                var result = await uploading;
                Assert.Equal(compiled, result.Compiled);
                Assert.Equal(uploadedAsset, result.AssetId);
                Assert.Equal(compiled == true ? 0 : 1, result.Errors.Count);

                // Matching the viewer's save path, the upload result does not wait for or query script state.
                Assert.Null(result.State);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.GetScriptRunning, TimeSpan.FromMilliseconds(200), token));
                Assert.Equal(2, posts);
                Assert.Equal(1, reads);

                var stateTask = client.Objects.GetScriptStateAsync(s_objectId, itemId, token);
                await grid.Simulator.ExpectAsync(MessageId.GetScriptRunning, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1, ScriptStateReplyXml(itemId, "<boolean>true</boolean>")));
                var state = await stateTask;
                Assert.True(state.Running);
                Assert.True(state.Mono);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
        [Fact]
        public async Task ObjectScriptUploadUsesEffectivePermissionsForAGroupOwnedItem()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = new Guid("12340000-0000-0000-0000-000000000001");
            var group = Guid.NewGuid();
            var uploadedAsset = new Guid("12340000-0000-0000-0000-000000000004");
            Span<byte> powers = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(powers, 1UL << 38); // GP_OBJECT_MANIPULATE
            var powersBase64 = Convert.ToBase64String(powers);
            grid.TaskInventoryHandler = (_, _) => Task.FromResult(GridFixture.Ok(
                $"<llsd><map><key>inventory_serial</key><integer>1</integer><key>contents</key><array>{TaskInventoryItemXml(s_objectId, "lsltext", owner: group, ownerMask: uint.MaxValue, group: group, groupOwned: true)}</array></map></llsd>"));
            grid.ScriptUploadHandler = (request, _) => request.RequestUri!.AbsolutePath == "/script-update"
                ? Task.FromResult(GridFixture.Ok("<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/script-uploader</uri></map></llsd>"))
                : Task.FromResult(GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>compiled</key><boolean>true</boolean><key>new_asset</key><uuid>{uploadedAsset:D}</uuid><key>errors</key><array/></map></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var memberships = client.Subscribe<GroupMembershipEvent>();
            using var objects = client.Subscribe<ObjectChangedEvent>();
            await using var membershipReader = memberships.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1, $"""
                    <map><key>message</key><string>AgentGroupDataUpdate</string><key>body</key><map>
                    <key>AgentData</key><array><map><key>AgentID</key><uuid>{GridFixture.Agent:D}</uuid></map></array>
                    <key>GroupData</key><array><map><key>GroupID</key><uuid>{group:D}</uuid>
                    <key>GroupName</key><string>Fixture Group</string>
                    <key>GroupPowers</key><binary>{powersBase64}</binary></map></array></map></map>
                    """));
                await ExpectEventAsync<GroupMembershipEvent>(membershipReader, item => item.GroupId == group);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104,
                    ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.CanModify));
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, _ => true);
                var result = await client.Objects.UploadScriptAsync(s_objectId, itemId,
                    "default { state_entry() {} }", running: false, cancellationToken: token);
                Assert.True(result.Compiled);
                Assert.Equal(uploadedAsset, result.AssetId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
