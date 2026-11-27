using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ObjectMaterialAndBehaviorEditsRefreshBeforeWritingAndWaitForSimulatorState(bool editBehavior)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var position = new Vector3(120, 130, 25);
                var initialFlags = ObjectFlags.Physics | ObjectFlags.Temporary;
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var edit = editBehavior == true
                    ? client.Objects.SetBehaviorAsync(s_objectId, new ObjectBehavior(Phantom: true), token)
                    : client.Objects.SetMaterialAsync(s_objectId, ObjectMaterial.Metal, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, position, initialFlags));
                var update = await grid.Simulator.ExpectAsync(editBehavior == true ? MessageId.ObjectFlagUpdate : MessageId.ObjectMaterial, token);
                if (editBehavior == true)
                {
                    Assert.Equal(41, update.Body.Length);
                    Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(32)));
                    Assert.Equal(new byte[] { 1, 1, 1, 0, 0 }, update.Body[36..]);
                }
                else
                {
                    Assert.Equal(38, update.Body.Length);
                    Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(33)));
                    Assert.Equal((byte)ObjectMaterial.Metal, update.Body[37]);
                }

                grid.Simulator.Ack(107, update.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.False(edit.IsCompleted);
                var flags = editBehavior == true ? initialFlags | ObjectFlags.Phantom : initialFlags;
                var material = editBehavior == true ? ObjectMaterial.Wood : ObjectMaterial.Metal;
                grid.Simulator.Send(MessageId.ObjectUpdate, 108, ObjectFull(43, s_objectId, position, flags, material: material));
                var state = await edit;
                Assert.Equal(flags, state.Flags);
                Assert.Equal(material, state.Material);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MaterialReadbackTimeoutReportsAnUnconfirmedOperationRatherThanSuccess()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            using var failures = client.Subscribe<ObjectOperationUnconfirmedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var failureReader = failures.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var position = new Vector3(120, 130, 25);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var edit = client.Objects.SetMaterialAsync(s_objectId, ObjectMaterial.Metal, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, position, ObjectFlags.None));
                var update = await grid.Simulator.ExpectAsync(MessageId.ObjectMaterial, token);
                grid.Simulator.Ack(107, update.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                while (grid.Clock.HasOneShotTimer(TimeSpan.FromSeconds(20)) == false)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                grid.Clock.Advance(TimeSpan.FromSeconds(21));
                Assert.Equal("ObjectMaterialReadbackTimeout", (await Assert.ThrowsAsync<ObjectException>(() => edit)).Code);
                var unconfirmed = await ExpectEventAsync<ObjectOperationUnconfirmedEvent>(failureReader, value => value.Operation == "SetMaterial");
                Assert.Equal("ObjectMaterialReadbackTimeout", unconfirmed.Code);
                Assert.Equal(ObjectMaterial.Wood, Assert.Single(client.Objects.GetObserved()).Material);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
