using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData(true, false)]
        [InlineData(false, false)]
        [InlineData(true, true)]
        public async Task ScriptSourceUsesInventoryAuthorizationAndRequiresCopyPermission(bool copyable, bool timeout)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = TransferFixture.Parameters.ItemId;
            grid.TaskInventoryHandler = (_, _) =>
            {
                var item = TaskInventoryItemXml(s_objectId, "lsltext");
                if (copyable == false)
                {
                    item = item.Replace("<binary>/////w==</binary>", "<integer>16384</integer>");
                }
                return Task.FromResult(GridFixture.Ok($"<llsd><map><key>inventory_serial</key><integer>1</integer><key>contents</key><array>{item}</array></map></llsd>"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            using var sources = client.Subscribe<ObjectScriptSourceEvent>();
            await using var reader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var sourceReader = sources.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var reading = client.Objects.GetScriptSourceAsync(s_objectId, itemId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                if (copyable == false)
                {
                    Assert.Equal("ObjectScriptSourceNotCopyable", (await Assert.ThrowsAsync<ObjectException>(() => reading)).Code);
                    return;
                }

                var request = await grid.Simulator.ExpectAsync(MessageId.TransferRequest, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.True((request.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(130, request.Body.Length);
                Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(16)));
                Assert.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(20)));
                Assert.Equal(101, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(24)));
                Assert.True(SimMessages.TryReadInventoryAssetParameters(request.Body.AsSpan(30), out var parameters));
                Assert.Equal(GridFixture.Agent, parameters.AgentId);
                Assert.Equal(GridFixture.Session, parameters.SessionId);
                Assert.Equal(GridFixture.Agent, parameters.OwnerId);
                Assert.Equal(s_objectId, parameters.ObjectId);
                Assert.Equal(itemId, parameters.ItemId);
                Assert.Equal(10, parameters.AssetType);
                Assert.Equal(Guid.Empty, parameters.AssetId);
                var transferId = new Guid(request.Body.AsSpan(0, 16), bigEndian: true);
                grid.Simulator.Ack(106, request.Sequence);
                Assert.False(reading.IsCompleted);
                if (timeout == true)
                {
                    grid.Clock.Advance(TimeSpan.FromSeconds(31));
                    var abort = await grid.Simulator.ExpectAsync(MessageId.TransferAbort, token);
                    Assert.True((abort.Flags & PacketFlags.Reliable) != 0);
                    Assert.Equal(transferId, new Guid(abort.Body.AsSpan(0, 16), bigEndian: true));
                    Assert.Equal("ObjectScriptSourceDownloadTimeout", (await Assert.ThrowsAsync<ObjectException>(() => reading)).Code);
                    return;
                }

                var resolved = parameters with { AssetId = TransferFixture.Parameters.AssetId };
                grid.Simulator.Send(MessageId.TransferPacket, 107, TransferFixture.Data(transferId, 0, 1, "test").Body);
                Assert.False(reading.IsCompleted);
                grid.Simulator.Send(MessageId.TransferInfo, 108, TransferFixture.Info(transferId, 4, resolved).Body);
                var source = await reading;
                Assert.Equal("test", source.Source);
                Assert.Equal(resolved.AssetId, source.AssetId);
                Assert.Same(source, (await ExpectEventAsync<ObjectScriptSourceEvent>(sourceReader, _ => true)).Script);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ScriptSourceUsesEffectiveItemPermissionsForANonOwner(bool modifiable)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = TransferFixture.Parameters.ItemId;
            var itemOwner = Guid.NewGuid();
            var granted = (uint)(ObjectPermissionBits.Copy | (modifiable == true ? ObjectPermissionBits.Modify : 0));
            grid.TaskInventoryHandler = (_, _) => Task.FromResult(GridFixture.Ok(
                $"<llsd><map><key>inventory_serial</key><integer>1</integer><key>contents</key><array>{TaskInventoryItemXml(s_objectId, "lsltext", owner: itemOwner, ownerMask: 0, everyoneMask: granted)}</array></map></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            await using var reader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104,
                    ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.CanModify));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var reading = client.Objects.GetScriptSourceAsync(s_objectId, itemId, token);
                if (modifiable == false)
                {
                    Assert.Equal("ObjectScriptNotModifiable", (await Assert.ThrowsAsync<ObjectException>(() => reading)).Code);
                    Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.TransferRequest, TimeSpan.FromMilliseconds(250), token));
                    return;
                }

                var request = await grid.Simulator.ExpectAsync(MessageId.TransferRequest, token);
                Assert.True(SimMessages.TryReadInventoryAssetParameters(request.Body.AsSpan(30), out var parameters));
                Assert.Equal(itemOwner, parameters.OwnerId);
                Assert.Equal(s_objectId, parameters.ObjectId);
                var transferId = new Guid(request.Body.AsSpan(0, 16), bigEndian: true);
                var resolved = parameters with { AssetId = TransferFixture.Parameters.AssetId };
                grid.Simulator.Send(MessageId.TransferPacket, 107, TransferFixture.Data(transferId, 0, 1, "test").Body);
                grid.Simulator.Send(MessageId.TransferInfo, 108, TransferFixture.Info(transferId, 4, resolved).Body);
                var source = await reading;
                Assert.Equal("test", source.Source);
                Assert.Equal(resolved.AssetId, source.AssetId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
