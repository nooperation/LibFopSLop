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
                // Attached sound state is stored on an observed object, as LLViewerObject::setAttachedSound does.
                grid.Simulator.Send(MessageId.ObjectUpdate, 104,
                    ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await WaitForAsync(() => client.Objects.GetObserved().Any(item => item.Id == s_objectId), token);
                grid.Simulator.Send(MessageId.AttachedSound, 106,
                    AttachedSoundBody(soundId, s_objectId, owner, 1.25f, 1), PacketFlags.None);
                var attached = await ExpectEventAsync<AttachedSoundEvent>(attachedReader, item => item.Sound.ObjectId == s_objectId);
                Assert.Equal(owner, attached.Sound.OwnerId);
                Assert.Equal(1.25f, attached.Sound.Gain);
                Assert.Equal(1, attached.Sound.Flags);
                var soundState = Assert.Single(client.Objects.GetObserved(), item => item.Id == s_objectId);
                Assert.Equal((soundId, owner, 1.25f, (byte)1),
                    (soundState.AttachedSoundId, soundState.AttachedSoundOwnerId, soundState.AttachedSoundGain, soundState.AttachedSoundFlags));

                using var gainEvents = client.Subscribe<AttachedSoundGainChangedEvent>();
                await using var gainReader = gainEvents.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.AttachedSoundGainChange, 107, AttachedGainBody(s_objectId, 0.5f), PacketFlags.None);
                var gain = await ExpectEventAsync<AttachedSoundGainChangedEvent>(gainReader, item => item.Change.ObjectId == s_objectId);
                Assert.Equal(0.5f, gain.Change.Gain);
                Assert.Equal(0.5f, client.Objects.GetObserved().Single(item => item.Id == s_objectId).AttachedSoundGain);

                // A null sound id is a stop and clears the stored loop.
                grid.Simulator.Send(MessageId.AttachedSound, 109,
                    AttachedSoundBody(Guid.Empty, s_objectId, owner, 0f, 0), PacketFlags.None);
                await ExpectEventAsync<AttachedSoundEvent>(attachedReader, item => item.Sound.ObjectId == s_objectId && item.Sound.SoundId == Guid.Empty);
                Assert.Equal(Guid.Empty, client.Objects.GetObserved().Single(item => item.Id == s_objectId).AttachedSoundId);

                using var preloads = client.Subscribe<SoundPreloadRequestedEvent>();
                await using var preloadReader = preloads.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.PreloadSound, 108, PreloadBody([(soundId, s_objectId, owner)]), PacketFlags.None);
                var preload = await ExpectEventAsync<SoundPreloadRequestedEvent>(preloadReader, item => item.Sounds.Count == 1);
                Assert.Equal(soundId, preload.Sounds[0].SoundId);

                // A muted owner and an unknown object are skipped; the audible row still preloads.
                await client.Chat.AddServerMuteAsync(owner, "Owner", ObjectMuteType.Agent, 0, token);
                await grid.Simulator.ExpectAsync(MessageId.UpdateMuteListEntry, token);
                var secondObject = Guid.NewGuid();
                var secondOwner = Guid.NewGuid();
                grid.Simulator.Send(MessageId.ObjectUpdate, 110,
                    ObjectFull(44, secondObject, new Vector3(121, 131, 25), ObjectFlags.None));
                await WaitForAsync(() => client.Objects.GetObserved().Any(item => item.Id == secondObject), token);
                grid.Simulator.Send(MessageId.PreloadSound, 111,
                    PreloadBody([(soundId, s_objectId, owner), (soundId, Guid.NewGuid(), owner), (soundId, secondObject, secondOwner)]),
                    PacketFlags.None);
                var filtered = await ExpectEventAsync<SoundPreloadRequestedEvent>(preloadReader, item => item.Sounds.Count == 1);
                Assert.Equal(secondObject, filtered.Sounds[0].ObjectId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SoundTriggersFromMatureRegionsRespectAgentMaturity()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var triggers = client.Subscribe<SoundTriggeredEvent>();
            await using var reader = triggers.ReadAllAsync(token).GetAsyncEnumerator(token);
            var soundId = Guid.NewGuid();
            var owner = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token, simAccess: 21);
                // Teen/unspecified access cannot hear a mature region, but an unknown handle stays permissive.
                grid.Simulator.Send(MessageId.SoundTrigger, 105,
                    SoundTriggerBody(soundId, owner, Guid.NewGuid(), Guid.Empty, GridFixture.RegionHandle, new Vector3(1, 2, 3), 1),
                    PacketFlags.None);
                grid.Simulator.Send(MessageId.SoundTrigger, 106,
                    SoundTriggerBody(soundId, owner, Guid.NewGuid(), Guid.Empty, 0, new Vector3(1, 2, 3), 1),
                    PacketFlags.None);
                var heard = await ExpectEventAsync<SoundTriggeredEvent>(reader, _ => true);
                Assert.Equal(0UL, heard.Sound.RegionHandle);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SoundTriggersFromMatureRegionsReachMatureAgents()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var login = new LibFopSLop.Protocol.Http.LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode,
                GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed) { AgentAccessMax = "A", AgentRegionAccess = "M" };
            await using var client = grid.CreateClient(enableDisplayNames: false, login: login);
            using var triggers = client.Subscribe<SoundTriggeredEvent>();
            await using var reader = triggers.ReadAllAsync(token).GetAsyncEnumerator(token);
            var soundId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token, simAccess: 21);
                grid.Simulator.Send(MessageId.SoundTrigger, 105,
                    SoundTriggerBody(soundId, Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, GridFixture.RegionHandle, new Vector3(1, 2, 3), 1),
                    PacketFlags.None);
                var heard = await ExpectEventAsync<SoundTriggeredEvent>(reader, item => item.Sound.SoundId == soundId);
                Assert.Equal(GridFixture.RegionHandle, heard.Sound.RegionHandle);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SoundTriggerHonorsAgentParcelSoundLocalAndTheTargetCellBit()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var parcels = client.Subscribe<ParcelPropertiesReceivedEvent>();
                await using var parcelReader = parcels.ReadAllAsync(token).GetAsyncEnumerator(token);
                using var triggers = client.Subscribe<SoundTriggeredEvent>();
                await using var triggerReader = triggers.ReadAllAsync(token).GetAsyncEnumerator(token);

                // The agent parcel's packed bitmap marks the (120, 130) cell and the parcel flag asks for
                // local-only audio, so a trigger inside that cell is audible while other cells are silent.
                var bitmap = new byte[64 * 64 / 8];
                var agentCell = 32 * 64 + 30;
                bitmap[agentCell / 8] |= (byte)(1 << (agentCell % 8));
                grid.Simulator.Send(MessageId.ParcelProperties, 110,
                    ParcelPropertiesBody(sequenceId: 0, parcelFlags: 1u << 15, bitmap: bitmap));
                var parcel = await ExpectEventAsync<ParcelPropertiesReceivedEvent>(parcelReader, item => item.Parcel.SequenceId == 0);
                Assert.True(parcel.Parcel.SoundLocal);
                Assert.True(parcel.Parcel.ContainsPosition(new Vector3(120.5f, 130.25f, 25)));
                Assert.False(parcel.Parcel.ContainsPosition(new Vector3(10, 10, 20)));
                Assert.False(parcel.Parcel.ContainsPosition(new Vector3(300, 10, 20)));

                var insideId = Guid.NewGuid();
                grid.Simulator.Send(MessageId.SoundTrigger, 111,
                    SoundTriggerBody(insideId, Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, GridFixture.RegionHandle,
                        new Vector3(120.5f, 130.25f, 25), 1), PacketFlags.None);
                var heard = await ExpectEventAsync<SoundTriggeredEvent>(triggerReader, item => item.Sound.SoundId == insideId);
                Assert.Equal(GridFixture.RegionHandle, heard.Sound.RegionHandle);

                await AssertNoSoundTriggerAsync(client, () => grid.Simulator.Send(MessageId.SoundTrigger, 112,
                    SoundTriggerBody(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, GridFixture.RegionHandle,
                        new Vector3(10, 10, 20), 1), PacketFlags.None), token);

                // Without the agent parcel flag, the target cell's PARCEL_SOUND_LOCAL overlay bit is the gate.
                grid.Simulator.Send(MessageId.ParcelProperties, 113,
                    ParcelPropertiesBody(sequenceId: 1, parcelFlags: 0, bitmap: new byte[64 * 64 / 8]));
                await ExpectEventAsync<ParcelPropertiesReceivedEvent>(parcelReader, item => item.Parcel.SequenceId == 1);

                var chunk = new byte[1024];
                var overlayCell = 2 * 64 + 2;
                chunk[overlayCell] |= 0x20;
                grid.Simulator.Send(MessageId.ParcelOverlay, 114, ParcelOverlayBody(0, chunk), PacketFlags.None);
                await WaitForAsync(() =>
                    client.Parcels.GetOverlay(GridFixture.RegionHandle)?.IsSoundLocal(new Vector3(10, 10, 0)) == true, token);

                await AssertNoSoundTriggerAsync(client, () => grid.Simulator.Send(MessageId.SoundTrigger, 115,
                    SoundTriggerBody(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, GridFixture.RegionHandle,
                        new Vector3(10, 10, 20), 1), PacketFlags.None), token);

                var audibleId = Guid.NewGuid();
                grid.Simulator.Send(MessageId.SoundTrigger, 116,
                    SoundTriggerBody(audibleId, Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, GridFixture.RegionHandle,
                        new Vector3(30, 30, 20), 1), PacketFlags.None);
                var audible = await ExpectEventAsync<SoundTriggeredEvent>(triggerReader, item => item.Sound.SoundId == audibleId);
                Assert.Equal(GridFixture.RegionHandle, audible.Sound.RegionHandle);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task NeighborSoundTriggerUsesThatRegionsParcelOverlay()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 120, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 121, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);

                var chunk = new byte[1024];
                chunk[2 * 64 + 2] |= 0x20;
                grid.Neighbor.Send(MessageId.ParcelOverlay, 122, ParcelOverlayBody(0, chunk), PacketFlags.None);
                await WaitForAsync(() =>
                    client.Parcels.GetOverlay(NeighborHandle)?.IsSoundLocal(new Vector3(10, 10, 0)) == true, token);

                await AssertNoSoundTriggerAsync(client, () => grid.Neighbor.Send(MessageId.SoundTrigger, 123,
                    SoundTriggerBody(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, NeighborHandle,
                        new Vector3(10, 10, 20), 1), PacketFlags.None), token);

                using var triggers = client.Subscribe<SoundTriggeredEvent>();
                await using var reader = triggers.ReadAllAsync(token).GetAsyncEnumerator(token);
                var audibleId = Guid.NewGuid();
                grid.Neighbor.Send(MessageId.SoundTrigger, 124,
                    SoundTriggerBody(audibleId, Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, NeighborHandle,
                        new Vector3(30, 30, 20), 1), PacketFlags.None);
                var heard = await ExpectEventAsync<SoundTriggeredEvent>(reader, item => item.Sound.SoundId == audibleId);
                Assert.Equal(NeighborHandle, heard.Sound.RegionHandle);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        private static async Task AssertNoSoundTriggerAsync(SecondLifeClient client, Action send, CancellationToken token)
        {
            using var subscription = client.Subscribe<SoundTriggeredEvent>();
            send();
            using var quiet = CancellationTokenSource.CreateLinkedTokenSource(token);
            quiet.CancelAfter(TimeSpan.FromMilliseconds(300));
            await using var enumerator = subscription.ReadAllAsync(quiet.Token).GetAsyncEnumerator(quiet.Token);
            try
            {
                Assert.False(await enumerator.MoveNextAsync());
            }
            catch (OperationCanceledException)
            {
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

        [Fact]
        public async Task AttachedSoundForAnUnobservedObjectIsPostponedThenAppliedOrExpires()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var soundId = Guid.Parse("bbbb2222-3333-4444-5555-666666666666");
            var owner = Guid.Parse("bbbb2222-3333-4444-5555-777777777777");
            var lateObject = Guid.Parse("bbbb2222-3333-4444-5555-888888888888");
            var expiredObject = Guid.Parse("bbbb2222-3333-4444-5555-999999999999");
            using var attachedEvents = client.Subscribe<AttachedSoundEvent>();
            await using var attachedReader = attachedEvents.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.AttachedSound, 104,
                    AttachedSoundBody(soundId, lateObject, owner, 0.75f, 0), PacketFlags.None);
                Assert.DoesNotContain(client.Objects.GetObserved(), item => item.Id == lateObject);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105,
                    ObjectFull(43, lateObject, new Vector3(10, 10, 10), ObjectFlags.None));
                var applied = await ExpectEventAsync<AttachedSoundEvent>(attachedReader, item => item.Sound.ObjectId == lateObject);
                Assert.Equal(soundId, applied.Sound.SoundId);
                Assert.Equal(soundId, client.Objects.GetObserved().Single(item => item.Id == lateObject).AttachedSoundId);

                // Postponed sounds expire after the viewer's 15-second maximum play delay.
                grid.Simulator.Send(MessageId.AttachedSound, 106,
                    AttachedSoundBody(soundId, expiredObject, owner, 0.75f, 0), PacketFlags.None);
                grid.Simulator.Send(MessageId.StartPingCheck, 107, [5, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                grid.Clock.Advance(TimeSpan.FromSeconds(16));
                grid.Simulator.Send(MessageId.ObjectUpdate, 108,
                    ObjectFull(44, expiredObject, new Vector3(20, 20, 20), ObjectFlags.None));
                grid.Simulator.Send(MessageId.StartPingCheck, 109, [6, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                using var noSound = new CancellationTokenSource();
                await using var absence = attachedEvents.ReadAllAsync(noSound.Token).GetAsyncEnumerator(noSound.Token);
                var pending = absence.MoveNextAsync().AsTask();
                await Task.Delay(TimeSpan.FromMilliseconds(100), token);
                Assert.False(pending.IsCompleted);
                noSound.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
                Assert.Equal(Guid.Empty, client.Objects.GetObserved().Single(item => item.Id == expiredObject).AttachedSoundId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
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
