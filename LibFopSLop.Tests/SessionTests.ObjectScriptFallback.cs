using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ObjectScriptCreationFallsBackToReliableRezScriptAndDoesNotCompleteOnAck()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var reads = 0;
            grid.TaskInventoryHandler = (_, _) =>
            {
                var contents = ++reads >= 3 ? TaskInventoryItemXml(s_objectId, "lsltext") : "";
                return Task.FromResult(GridFixture.Ok($"<llsd><map><key>inventory_serial</key><integer>1</integer><key>contents</key><array>{contents}</array></map></llsd>"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var full = ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, full);
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var creating = client.Objects.CreateScriptAsync(s_objectId, "Script", "Description", cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, full);
                var rez = await grid.Simulator.ExpectAsync(MessageId.RezScript, token);
                Assert.True((rez.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(211, rez.Body.Length);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(rez.Body.AsSpan(48)));
                Assert.Equal(0, rez.Body[52]);
                Assert.Equal(Guid.Empty, new Guid(rez.Body.AsSpan(53, 16), bigEndian: true));
                Assert.Equal(s_objectId, new Guid(rez.Body.AsSpan(69, 16), bigEndian: true));
                Assert.Equal(0, rez.Body[^1]);
                grid.Simulator.Ack(107, rez.Sequence);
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
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void RezScriptWireChecksumMatchesViewerInventoryChecksum()
        {
            const int CreationDate = 1234567890;
            var body = SimMessages.RezScript(GridFixture.Agent, GridFixture.Session, s_objectId, Guid.Empty, 43, "Script", "Description", false, CreationDate);
            Assert.Equal(211, body.Length);
            Assert.Equal(0x7fffffffu, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(133)));
            Assert.Equal(0x7fffffffu, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(137)));
            Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(141)));
            Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(145)));
            Assert.Equal(0x8e000u, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(149)));
            Assert.Equal(10, body[170]);
            Assert.Equal(10, body[171]);
            Assert.Equal(CreationDate, BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(body.Length - 9)));
            Assert.Equal(0xf732d2a0u, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(body.Length - 5)));
        }

        [Fact]
        public void RezScriptCarriesTheActiveGroupLuaSubtypeAndTemplateBlock()
        {
            const int CreationDate = 1234567890;
            var group = Guid.NewGuid();
            var template = Guid.NewGuid();
            var body = SimMessages.RezScript(GridFixture.Agent, GridFixture.Session, s_objectId, group, 43, "Lua",
                "Description", true, CreationDate, 1, template);
            Assert.Equal(224, body.Length);
            Assert.Equal(group, new Guid(body.AsSpan(32, 16), bigEndian: true));
            Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(48)));
            Assert.Equal(1, body[52]);
            Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(172)) & 0xffu);
            Assert.Equal(1, body[207]);
            Assert.Equal(template, new Guid(body.AsSpan(208, 16), bigEndian: true));
        }
    }
}
