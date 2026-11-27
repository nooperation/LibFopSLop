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
        public async Task NextOwnerPermissionEditsDoNotRequireModifyAndWaitForExactMaskReadback(bool ownerCanModify)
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
                const uint InitialMask = (uint)(ObjectPermissionBits.Copy | ObjectPermissionBits.Transfer | ObjectPermissionBits.Move);
                const uint ExpectedMask = InitialMask & ~(uint)ObjectPermissionBits.Copy;
                var ownerMask = ownerCanModify == true ? uint.MaxValue : uint.MaxValue & ~(uint)ObjectPermissionBits.Modify;
                var body = ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, body);
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var edit = client.Objects.SetPermissionsAsync(s_objectId, new ObjectPermissionChange(ObjectPermissionField.NextOwner, ObjectPermissionBits.Copy, false), token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                var properties = ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object", nextOwnerMask: InitialMask, ownerMask: ownerMask);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, properties);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, body);
                var update = await grid.Simulator.ExpectAsync(MessageId.ObjectPermissions, token);
                Assert.Equal(44, update.Body.Length);
                Assert.Equal((byte)0, update.Body[32]);
                Assert.Equal((byte)1, update.Body[33]);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(34)));
                Assert.Equal((byte)16, update.Body[38]);
                Assert.Equal((byte)0, update.Body[39]);
                Assert.Equal((uint)ObjectPermissionBits.Copy, BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(40)));
                grid.Simulator.Ack(107, update.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                Assert.False(edit.IsCompleted);
                grid.Simulator.Send(MessageId.ObjectProperties, 108, properties);
                while (grid.Clock.HasOneShotTimer(TimeSpan.FromMilliseconds(200)) == false)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                Assert.False(edit.IsCompleted);
                grid.Clock.Advance(TimeSpan.FromMilliseconds(200));
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 109, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object", nextOwnerMask: ExpectedMask, ownerMask: ownerMask));
                Assert.Equal(ExpectedMask, (await edit).NextOwnerMask);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task NextOwnerPermissionEditsRefuseNoCopyAndNoTransferCombinationsBeforeMutation()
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
                var body = ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, body);
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var edit = client.Objects.SetPermissionsAsync(s_objectId, new ObjectPermissionChange(ObjectPermissionField.NextOwner, ObjectPermissionBits.Transfer, false), token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object", nextOwnerMask: (uint)ObjectPermissionBits.Transfer));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, body);
                Assert.Equal("NextOwnerRequiresCopyOrTransfer", (await Assert.ThrowsAsync<ObjectException>(() => edit)).Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
