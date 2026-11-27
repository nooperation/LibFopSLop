using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData("start")]
        [InlineData("stop")]
        [InlineData("reset")]
        [InlineData("reject")]
        public async Task ObjectScriptControlsUseOwnedModifiablePreflightAndExplicitConfirmation(string operation)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = new Guid("12340000-0000-0000-0000-000000000001");
            grid.TaskInventoryHandler = (_, _) => Task.FromResult(GridFixture.Ok(
                $"<llsd><map><key>inventory_serial</key><integer>1</integer><key>contents</key><array>{TaskInventoryItemXml(s_objectId, "lsltext")}</array></map></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            using var resets = client.Subscribe<ObjectScriptResetRequestedEvent>();
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var resetReader = resets.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, _ => true);
                var running = operation == "start";
                Task request = operation == "reset"
                    ? client.Objects.RequestScriptResetAsync(s_objectId, itemId, token)
                    : client.Objects.SetScriptRunningAsync(s_objectId, itemId, running, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                var ownerMask = operation == "reject" ? 0u : uint.MaxValue;
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object", ownerMask: ownerMask));
                if (operation == "reject")
                {
                    var error = await Assert.ThrowsAsync<ObjectException>(async () => await request);
                    Assert.Equal("ObjectNotModifiable", error.Code);
                    return;
                }

                var packet = await grid.Simulator.ExpectAsync(operation == "reset" ? MessageId.ScriptReset : MessageId.SetScriptRunning, token);
                Assert.True((packet.Flags & PacketFlags.Reliable) != 0);
                Assert.False((packet.Flags & PacketFlags.ZeroCoded) != 0);
                const int GuidSize = 16;
                Assert.Equal(operation == "reset" ? 4 * GuidSize : 4 * GuidSize + 1, packet.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(packet.Body.AsSpan(0, GuidSize), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(packet.Body.AsSpan(GuidSize, GuidSize), bigEndian: true));
                Assert.Equal(s_objectId, new Guid(packet.Body.AsSpan(2 * GuidSize, GuidSize), bigEndian: true));
                Assert.Equal(itemId, new Guid(packet.Body.AsSpan(3 * GuidSize, GuidSize), bigEndian: true));
                if (operation == "reset")
                {
                    await request;
                    await ExpectEventAsync<ObjectScriptResetRequestedEvent>(resetReader, item => item.ObjectId == s_objectId && item.ItemId == itemId);
                    return;
                }

                Assert.Equal(running == true ? 1 : 0, packet.Body[4 * GuidSize]);
                grid.Simulator.Ack(106, packet.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 107, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.GetScriptRunning, token);
                Assert.False(request.IsCompleted);
                var flag = running == true ? "<boolean>true</boolean>" : "<boolean>false</boolean>";
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1, ScriptStateReplyXml(itemId, flag)));
                var state = await (Task<ObjectScriptState>)request;
                Assert.Equal(running, state.Running);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
