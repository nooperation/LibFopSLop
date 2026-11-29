using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task SoundTriggerAndAttachedSoundPublishTypedSnapshots()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var soundId = Guid.Parse("aaaa2222-3333-4444-5555-666666666666");
            var owner = Guid.Parse("aaaa2222-3333-4444-5555-777777777777");
            var parent = Guid.Parse("aaaa2222-3333-4444-5555-888888888888");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var triggers = client.Subscribe<SoundTriggeredEvent>();
                await using var triggerReader = triggers.ReadAllAsync(token).GetAsyncEnumerator(token);
                var position = new Vector3(120.5f, 130.25f, 25);
                grid.Simulator.Send(MessageId.SoundTrigger, 105,
                    SoundTriggerBody(soundId, owner, s_objectId, parent, GridFixture.RegionHandle, position, 0.75f), PacketFlags.None);
                var triggered = await ExpectEventAsync<SoundTriggeredEvent>(triggerReader, item => item.Sound.SoundId == soundId);
                Assert.Equal(s_objectId, triggered.Sound.ObjectId);
                Assert.Equal(parent, triggered.Sound.ParentId);
                Assert.Equal(GridFixture.RegionHandle, triggered.Sound.RegionHandle);
                Assert.Equal(position, triggered.Sound.Position);
                Assert.Equal(0.75f, triggered.Sound.Gain);

                using var attachedEvents = client.Subscribe<AttachedSoundEvent>();
                await using var attachedReader = attachedEvents.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.AttachedSound, 106,
                    AttachedSoundBody(soundId, s_objectId, owner, 1.25f, 1), PacketFlags.None);
                var attached = await ExpectEventAsync<AttachedSoundEvent>(attachedReader, item => item.Sound.ObjectId == s_objectId);
                Assert.Equal(owner, attached.Sound.OwnerId);
                Assert.Equal(1.25f, attached.Sound.Gain);
                Assert.Equal(1, attached.Sound.Flags);

                using var gainEvents = client.Subscribe<AttachedSoundGainChangedEvent>();
                await using var gainReader = gainEvents.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.AttachedSoundGainChange, 107, AttachedGainBody(s_objectId, 0.5f), PacketFlags.None);
                var gain = await ExpectEventAsync<AttachedSoundGainChangedEvent>(gainReader, item => item.Change.ObjectId == s_objectId);
                Assert.Equal(0.5f, gain.Change.Gain);

                using var preloads = client.Subscribe<SoundPreloadRequestedEvent>();
                await using var preloadReader = preloads.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.PreloadSound, 108, PreloadBody([(soundId, s_objectId, owner)]), PacketFlags.None);
                var preload = await ExpectEventAsync<SoundPreloadRequestedEvent>(preloadReader, item => item.Sounds.Count == 1);
                Assert.Equal(soundId, preload.Sounds[0].SoundId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void SoundParsersRejectShortOversizedAndMismatchedBodies()
        {
            var position = new Vector3(1, 2, 3);
            var trigger = SoundTriggerBody(GridFixture.Agent, GridFixture.Session, s_objectId, Guid.Empty, 1, position, 1);
            Assert.True(SimMessages.TryReadSoundTrigger(trigger, out var parsed));
            Assert.Equal(position, parsed.Position);
            Assert.False(SimMessages.TryReadSoundTrigger(trigger[..^1], out _));
            Assert.False(SimMessages.TryReadSoundTrigger([.. trigger, 0], out _));

            var attached = AttachedSoundBody(GridFixture.Agent, s_objectId, GridFixture.Session, 1, 0);
            Assert.True(SimMessages.TryReadAttachedSound(attached, out var attachedParsed));
            Assert.Equal(s_objectId, attachedParsed.ObjectId);
            Assert.False(SimMessages.TryReadAttachedSound(attached[..^2], out _));

            Assert.True(SimMessages.TryReadAttachedSoundGainChange(AttachedGainBody(s_objectId, 1), out _));
            Assert.False(SimMessages.TryReadAttachedSoundGainChange(new byte[8], out _));

            var preload = PreloadBody([(GridFixture.Agent, s_objectId, GridFixture.Session), (GridFixture.Session, s_objectId, GridFixture.Agent)]);
            Assert.True(SimMessages.TryReadPreloadSound(preload, 64, out var rows));
            Assert.Equal(2, rows.Length);
            Assert.Equal(GridFixture.Agent, rows[0].SoundId);
            Assert.Equal(s_objectId, rows[0].ObjectId);
            Assert.Equal(GridFixture.Session, rows[0].OwnerId);
            Assert.False(SimMessages.TryReadPreloadSound(preload, 1, out _));
            Assert.False(SimMessages.TryReadPreloadSound(new byte[] { 0 }, 64, out _));
        }

        [Fact]
        public async Task SoundClientSendsTheViewerTriggerWithNullObjectFields()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var soundId = Guid.Parse("eeee9999-1111-2222-3333-444444444444");
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Sounds.TriggerAsync(soundId, 0.75f, token);
                var packet = await grid.Simulator.ExpectAsync(MessageId.SoundTrigger, token);
                Assert.Equal(88, packet.Body.Length);
                Assert.True((packet.Flags & (PacketFlags.Reliable | PacketFlags.ZeroCoded)) == 0);
                Assert.Equal(soundId, new Guid(packet.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(Guid.Empty, new Guid(packet.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(Guid.Empty, new Guid(packet.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(Guid.Empty, new Guid(packet.Body.AsSpan(48, 16), bigEndian: true));
                var handle = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(packet.Body.AsSpan(64));
                var gain = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(packet.Body.AsSpan(84));
                Assert.Equal(GridFixture.RegionHandle, handle);
                Assert.Equal(0.75f, gain);
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Sounds.TriggerAsync(Guid.Empty, cancellationToken: token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Sounds.TriggerAsync(soundId, float.NaN, token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] SoundTriggerBody(Guid soundId, Guid ownerId, Guid objectId, Guid parentId, ulong regionHandle,
            Vector3 position, float gain)
        {
            var body = new byte[4 * 16 + 8 + 12 + 4];
            soundId.TryWriteBytes(body.AsSpan(0), bigEndian: true, out _);
            ownerId.TryWriteBytes(body.AsSpan(16), bigEndian: true, out _);
            objectId.TryWriteBytes(body.AsSpan(32), bigEndian: true, out _);
            parentId.TryWriteBytes(body.AsSpan(48), bigEndian: true, out _);
            BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(64), regionHandle);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(72), position.X);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(76), position.Y);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(80), position.Z);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(84), gain);
            return body;
        }

        private static byte[] AttachedSoundBody(Guid soundId, Guid objectId, Guid ownerId, float gain, byte flags)
        {
            var body = new byte[3 * 16 + 4 + 1];
            soundId.TryWriteBytes(body.AsSpan(0), bigEndian: true, out _);
            objectId.TryWriteBytes(body.AsSpan(16), bigEndian: true, out _);
            ownerId.TryWriteBytes(body.AsSpan(32), bigEndian: true, out _);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(48), gain);
            body[52] = flags;
            return body;
        }

        private static byte[] AttachedGainBody(Guid objectId, float gain)
        {
            var body = new byte[16 + 4];
            objectId.TryWriteBytes(body.AsSpan(0), bigEndian: true, out _);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(16), gain);
            return body;
        }

        private static byte[] PreloadBody((Guid SoundId, Guid ObjectId, Guid OwnerId)[] rows)
        {
            var body = new byte[1 + rows.Length * 48];
            body[0] = checked((byte)rows.Length);
            for (var index = 0; index < rows.Length; index++)
            {
                var offset = 1 + index * 48;
                rows[index].ObjectId.TryWriteBytes(body.AsSpan(offset), bigEndian: true, out _);
                rows[index].OwnerId.TryWriteBytes(body.AsSpan(offset + 16), bigEndian: true, out _);
                rows[index].SoundId.TryWriteBytes(body.AsSpan(offset + 32), bigEndian: true, out _);
            }

            return body;
        }
    }
}
