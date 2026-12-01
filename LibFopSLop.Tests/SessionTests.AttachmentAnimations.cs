using System.Buffers.Binary;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task DetachingAnAttachmentStopsOnlyItsLinksetAnimations()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token); // Startup DND cleanup.
                var root = Guid.NewGuid();
                var child = Guid.NewGuid();
                var retained = Guid.NewGuid();
                var deformer = Guid.NewGuid();
                var stand = Guid.NewGuid();
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, OutfitAvatarObject());
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 105, SceneObject(50, 42, root));
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 106, SceneObject(51, 50, child));
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 107, SceneObject(52, 42, retained));
                var animations = SourcedAnimations((deformer, child), (stand, retained));
                grid.Simulator.Send(MessageId.AvatarAnimation, 108, animations);
                grid.Simulator.Send(MessageId.AvatarAnimation, 109, animations[..57]);
                grid.Simulator.Send(MessageId.KillObject, 110, RemovedObject(50));

                var stop = await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token);
                Assert.True(stop.Flags.HasFlag(PacketFlags.Reliable));
                Assert.Equal(deformer, new Guid(stop.Body.AsSpan(33, 16), bigEndian: true));
                Assert.Equal(0, stop.Body[49]);

                grid.Simulator.Send(MessageId.KillObject, 111, RemovedObject(52));
                var remainingStop = await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token);
                Assert.Equal(stand, new Guid(remainingStop.Body.AsSpan(33, 16), bigEndian: true));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] SceneObject(uint localId, uint parent, Guid id)
        {
            var body = new byte[105];
            BinaryPrimitives.WriteUInt64LittleEndian(body, GridFixture.RegionHandle);
            body[10] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(15), 88);
            var entry = body.AsSpan(17);
            id.TryWriteBytes(entry, bigEndian: true, out _);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[16..], localId);
            entry[20] = 9;
            entry[64] = 0x20;
            BinaryPrimitives.WriteUInt32LittleEndian(entry[84..], parent);
            return body;
        }

        private static byte[] SourcedAnimations(params (Guid Animation, Guid Source)[] entries)
        {
            var body = new byte[19 + entries.Length * 36];
            GridFixture.Agent.TryWriteBytes(body, bigEndian: true, out _);
            body[16] = (byte)entries.Length;
            var sources = 17 + entries.Length * 20;
            body[sources] = (byte)entries.Length;
            for (var i = 0; i < entries.Length; i++)
            {
                entries[i].Animation.TryWriteBytes(body.AsSpan(17 + i * 20), bigEndian: true, out _);
                entries[i].Source.TryWriteBytes(body.AsSpan(sources + 1 + i * 16), bigEndian: true, out _);
            }

            return body;
        }

        private static byte[] RemovedObject(uint localId)
        {
            var body = new byte[5];
            body[0] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1), localId);
            return body;
        }
    }
}
