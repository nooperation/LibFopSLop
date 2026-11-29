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
        public async Task ObjectScriptStateRequiresMatchingEventQueueReplyNotAck(bool running)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = new Guid("12340000-0000-0000-0000-000000000001");
            grid.TaskInventoryHandler = (_, _) => Task.FromResult(GridFixture.Ok(
                $"<llsd><map><key>inventory_serial</key><integer>1</integer><key>contents</key><array>{TaskInventoryItemXml(s_objectId, "lsltext")}</array></map></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            using var states = client.Subscribe<ObjectScriptStateEvent>();
            using var diagnostics = client.Subscribe<EventQueueDiagnosticEvent>();
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var stateReader = states.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var diagnosticReader = diagnostics.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, _ => true);
                var query = client.Objects.GetScriptStateAsync(s_objectId, itemId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object", ownerMask: 0));
                var request = await grid.Simulator.ExpectAsync(MessageId.GetScriptRunning, token);
                Assert.Equal(32, request.Body.Length);
                Assert.Equal(s_objectId, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(itemId, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.False((request.Flags & PacketFlags.ZeroCoded) != 0);
                grid.Simulator.Ack(106, request.Sequence);
                Assert.False(query.IsCompleted);
                var flag = running == true ? "<boolean>true</boolean>" : "<boolean>false</boolean>";
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1, ScriptStateReplyXml(GridFixture.Agent, flag)));
                await ExpectEventAsync<ObjectScriptStateEvent>(stateReader, item => item.State.ItemId == GridFixture.Agent);
                Assert.False(query.IsCompleted);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(2, ScriptStateReplyXml(itemId, "<integer>1</integer>")));
                await ExpectEventAsync<EventQueueDiagnosticEvent>(diagnosticReader, item => item.Code == "MalformedScriptRunningReply");
                Assert.False(query.IsCompleted);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(3, ScriptStateReplyXml(itemId, flag)));
                var result = await query;
                Assert.Equal((s_objectId, itemId, running), (result.ObjectId, result.ItemId, result.Running));
                Assert.True(result.Mono);
                Assert.Null(result.Luau);
                Assert.Null(result.LuauLanguage);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectScriptStateUsesTheCachedTaskInventoryWithoutASecondCapabilityRead()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = new Guid("12340000-0000-0000-0000-000000000001");
            var reads = 0;
            grid.TaskInventoryHandler = (_, _) =>
            {
                Interlocked.Increment(ref reads);
                return Task.FromResult(GridFixture.Ok(
                    $"<llsd><map><key>inventory_serial</key><integer>1</integer><key>contents</key><array>{TaskInventoryItemXml(s_objectId, "lsltext")}</array></map></llsd>"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            await using var reader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var inventory = await client.Objects.GetInventoryAsync(s_objectId, token);
                Assert.Single(inventory.Items);
                Assert.Equal(1, reads);
                var query = client.Objects.GetScriptStateAsync(s_objectId, itemId, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.GetScriptRunning, token);
                grid.Simulator.Ack(105, request.Sequence);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1, ScriptStateReplyXml(itemId, "<boolean>true</boolean>")));
                Assert.True((await query).Running);
                Assert.Equal(1, reads);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static string ScriptStateReplyXml(Guid itemId, string running)
        {
            return $"""
                <map><key>message</key><string>ScriptRunningReply</string><key>body</key><map>
                <key>Script</key><array><map><key>ObjectID</key><uuid>{s_objectId:D}</uuid>
                <key>ItemID</key><uuid>{itemId:D}</uuid><key>Running</key>{running}
                <key>Mono</key><boolean>true</boolean></map></array></map></map>
                """;
        }
    }
}
