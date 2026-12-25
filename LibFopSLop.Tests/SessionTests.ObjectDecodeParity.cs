using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    /// <summary>Wire decoding parity with LLViewerObject/LLVOVolume::processUpdateMessage and the object cache.</summary>
    public sealed partial class SessionTests
    {
        [Fact]
        public void TerseTextureEntryIsReadAfterItsS32LengthPrefix()
        {
            byte[] entry = [0x10, 0x20, 0x30, 0x40, 0x50];
            Assert.True(SimMessages.TryReadSceneDeltas(ObjectTerse(41, new Vector3(1, 2, 3), Quaternion.Identity, textureEntry: entry),
                GridFixture.RegionHandle, out var deltas));
            Assert.Equal(entry, Assert.Single(deltas).TextureEntry.ToArray());

            // Shorter than the prefix, a negative length or a length past the field: unpackBinaryData rejects them.
            Assert.True(SimMessages.TerseTextureEntry([1, 0, 0]).IsEmpty);
            Assert.True(SimMessages.TerseTextureEntry([0xFF, 0xFF, 0xFF, 0xFF, 1]).IsEmpty);
            Assert.True(SimMessages.TerseTextureEntry([2, 0, 0, 0, 1]).IsEmpty);
            Assert.True(SimMessages.TerseTextureEntry([0, 0, 0, 0]).IsEmpty);
            Assert.Equal(new byte[] { 9 }, SimMessages.TerseTextureEntry([1, 0, 0, 0, 9, 7]).ToArray());
        }

        [Fact]
        public void AvatarTerseRowsCarryTheFootPlane()
        {
            // LLViewerObject::processUpdateMessage reads an avatar row's CollisionPlane and calls setFootPlane.
            var plane = new Vector4(0f, 0f, 1f, 22.5f);
            Assert.True(SimMessages.TryReadSceneDeltas(
                ObjectTerse(41, new Vector3(1, 2, 3), Quaternion.Identity, footPlane: plane),
                GridFixture.RegionHandle,
                out var deltas));
            var delta = Assert.Single(deltas);
            Assert.True(delta.IsAvatar);
            Assert.Equal(plane, delta.FootPlane);
            Assert.Equal(new Vector3(1, 2, 3), delta.Position);

            Assert.True(SimMessages.TryReadSceneDeltas(ObjectTerse(42, new Vector3(1, 2, 3), Quaternion.Identity), GridFixture.RegionHandle, out var objects));
            Assert.Null(Assert.Single(objects).FootPlane);
        }

        [Fact]
        public void QuantizedZeroDecodesToExactlyZero()
        {
            // 32768 is the nearest code to zero in [-64, 64]; without U16_to_F32's snap it decodes to about 0.00098.
            Assert.Equal(0f, SimMessages.U16ToFloat(32768, -64f, 64f));
            Assert.Equal(0f, SimMessages.U16ToFloat(32767, -64f, 64f));
            Assert.Equal(64f, SimMessages.U16ToFloat(ushort.MaxValue, -64f, 64f));
            Assert.Equal(0f, SimMessages.U8ToFloat(128, -1f, 1f));

            Assert.True(SimMessages.TryReadSceneDeltas(ObjectTerse(41, new Vector3(1, 2, 3), Quaternion.Identity), GridFixture.RegionHandle, out var deltas));
            var delta = Assert.Single(deltas);
            Assert.Equal(Vector3.Zero, delta.AngularVelocity);
            Assert.Equal(Vector3.Zero, delta.Velocity);
            Assert.Equal(Vector3.Zero, delta.Acceleration);
            Assert.Equal(Quaternion.Identity, delta.Rotation);
        }

        [Fact]
        public void TerseUpdatesApplyTheStateByteAsTheAttachmentState()
        {
            var region = GridFixture.RegionHandle;
            var controller = CreatePublishingController(_ => { });
            controller.Observe(new Packet(MessageId.ObjectUpdate, 1, ObjectFull(41, s_objectId, new Vector3(1, 2, 3), ObjectFlags.None, state: 5), 0, []), region);
            Assert.True(controller.TryGetObserved(s_objectId, out var full));
            Assert.Equal((byte)5, full.AttachmentState);

            controller.Observe(new Packet(MessageId.ImprovedTerseObjectUpdate, 2, ObjectTerse(41, new Vector3(1, 2, 4), Quaternion.Identity, state: 9), 0, []), region);
            Assert.True(controller.TryGetObserved(s_objectId, out var terse));
            Assert.Equal((byte)9, terse.AttachmentState);
        }

        [Fact]
        public void ReparentingFullUpdateReplacesANewerTerseTransform()
        {
            var region = GridFixture.RegionHandle;
            var controller = CreatePublishingController(_ => { });
            controller.Observe(new Packet(MessageId.ObjectUpdate, 1, ObjectFull(41, s_objectId, new Vector3(10, 20, 30), ObjectFlags.None), 0, []), region);
            controller.Observe(new Packet(MessageId.ImprovedTerseObjectUpdate, 5, ObjectTerse(41, new Vector3(11, 20, 30), Quaternion.Identity), 0, []), region);

            // Same parent: an older full row keeps the newer terse position.
            controller.Observe(new Packet(MessageId.ObjectUpdate, 3, ObjectFull(41, s_objectId, new Vector3(50, 50, 50), ObjectFlags.None), 0, []), region);
            Assert.True(controller.TryGetObserved(s_objectId, out var kept));
            Assert.Equal(new Vector3(11, 20, 30), kept.Position);

            // A new parent puts the object in that parent's frame; the old region-frame position is meaningless there.
            controller.Observe(new Packet(MessageId.ObjectUpdate, 4, ObjectFull(41, s_objectId, new Vector3(0.5f, 0, 1), ObjectFlags.None, parentLocalId: 7), 0, []), region);
            Assert.True(controller.TryGetObserved(s_objectId, out var linked));
            Assert.Equal(7u, linked.ParentLocalId);
            Assert.Equal(new Vector3(0.5f, 0, 1), linked.Position);
        }

        [Fact]
        public void CompressedTreesAndGrassCarryPcodeSpeciesAndState()
        {
            var region = GridFixture.RegionHandle;
            var controller = CreatePublishingController(_ => { });
            var treeId = Guid.Parse("aaaa5555-6666-7777-8888-999999999999");
            var grassId = Guid.Parse("aaaa6666-7777-8888-9999-aaaaaaaaaaaa");

            // Flag 0x2: one species byte, then the generic tail (here zero extra parameters).
            controller.Observe(new Packet(MessageId.ObjectUpdateCompressed, 1,
                CompressedObjectWithDetails(80, treeId, 0x2, 0, [12, 0], [], [], pcode: 255), 0, []), region);
            Assert.True(controller.TryGetObserved(treeId, out var tree));
            Assert.Equal((byte)255, tree.Pcode);
            Assert.Equal(new byte[] { 12 }, tree.GenericData.ToArray());
            Assert.Null(tree.LinksetPrimCount);

            // Grass takes its species from the State byte (LLVOGrass::updateSpecies).
            controller.Observe(new Packet(MessageId.ObjectUpdateCompressed, 2,
                CompressedObjectWithDetails(81, grassId, 0, 3, [0], [], [], pcode: 95), 0, []), region);
            Assert.True(controller.TryGetObserved(grassId, out var grass));
            Assert.Equal((byte)95, grass.Pcode);
            Assert.Equal((byte)3, grass.AttachmentState);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AnUpdateWithoutGenericDataClearsTheCountOfParts(bool compressed)
        {
            var region = GridFixture.RegionHandle;
            var controller = CreatePublishingController(_ => { });
            controller.Observe(new Packet(MessageId.ObjectUpdate, 1, ObjectFull(60, s_objectId, new Vector3(1, 2, 3), ObjectFlags.None, genericData: [2]), 0, []), region);
            Assert.True(controller.TryGetObserved(s_objectId, out var linked));
            Assert.Equal(2, linked.LinksetPrimCount);

            controller.Observe(compressed
                ? new Packet(MessageId.ObjectUpdateCompressed, 2, CompressedObject(60, 0, s_objectId, 0, x: 3f), 0, [])
                : new Packet(MessageId.ObjectUpdate, 2, ObjectFull(60, s_objectId, new Vector3(1, 2, 3), ObjectFlags.None), 0, []), region);
            Assert.True(controller.TryGetObserved(s_objectId, out var alone));
            Assert.Null(alone.LinksetPrimCount);
        }

        [Fact]
        public void CompressedScratchpadIsSizeThenBinaryBlock()
        {
            var region = GridFixture.RegionHandle;
            var controller = CreatePublishingController(_ => { });
            controller.Observe(new Packet(MessageId.ObjectUpdateCompressed, 1,
                CompressedObject(60, 0, s_objectId, 0x20 | 0x01 | 0x04, x: 3f, text: "after scratchpad", genericData: [4, 9]), 0, []), region);
            Assert.True(controller.TryGetObserved(s_objectId, out var observed));
            Assert.Equal(new byte[] { 4, 9 }, observed.GenericData.ToArray());
            Assert.Equal(4, observed.LinksetPrimCount);
            Assert.Equal("after scratchpad", observed.Text);
        }

        [Fact]
        public void CompressedNewFormatParticlesFollowTheTextureAnimation()
        {
            var region = GridFixture.RegionHandle;
            var controller = CreatePublishingController(_ => { });
            var textureId = Guid.NewGuid();
            var legacy = ParticleLegacyBlock(textureId);
            var particles = new byte[sizeof(int) + 68 + sizeof(int) + 18];
            BinaryPrimitives.WriteInt32LittleEndian(particles, 68);
            legacy.AsSpan(0, 68).CopyTo(particles.AsSpan(sizeof(int)));
            BinaryPrimitives.WriteInt32LittleEndian(particles.AsSpan(sizeof(int) + 68), 18);
            legacy.AsSpan(68).CopyTo(particles.AsSpan(2 * sizeof(int) + 68));
            var fullShape = ObjectFull(60, s_objectId, new Vector3(1, 2, 3), ObjectFlags.None)[120..143];
            byte[] packedShape = [fullShape[0], .. fullShape[2..17], fullShape[1], .. fullShape[17..]];
            var faces = SimTextureEntries.Encode([new SimTextureFace(Guid.NewGuid(), 255, 255, 255, 255, 1, 1, 0, 0, 0, 0, 0, 0, Guid.Empty)]);
            var animation = new byte[16];
            animation[0] = 1;

            controller.Observe(new Packet(MessageId.ObjectUpdateCompressed, 1,
                CompressedObjectWithDetails(60, s_objectId, 0x20, 0, [0], packedShape, faces, textureAnimation: animation, particleSystem: particles), 0, []), region);
            Assert.True(controller.TryGetObserved(s_objectId, out var observed));
            Assert.Equal(animation, observed.TextureAnimation);
            var particle = Assert.IsType<SimParticleSystem>(observed.ParticleSystem);
            Assert.Equal(0x12345678u, particle.Crc);
            Assert.Equal(textureId, particle.TextureId);

            // A compressed volume row without 0x8 or 0x400 removes the source.
            controller.Observe(new Packet(MessageId.ObjectUpdateCompressed, 2,
                CompressedObjectWithDetails(60, s_objectId, 0x20, 0, [0], packedShape, faces), 0, []), region);
            Assert.True(controller.TryGetObserved(s_objectId, out var cleared));
            Assert.Null(cleared.ParticleSystem);
            Assert.Null(cleared.TextureAnimation);
        }

        [Fact]
        public void MalformedRenderMaterialParameterOnlyDropsThatParameter()
        {
            var light = SimMessages.EncodeLight(new SimLightParams(255, 128, 0, 200, 20, 10, 0.75f));
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write((byte)2);
                writer.Write((ushort)SimExtraParamType.RenderMaterial);
                writer.Write(3);
                writer.Write(new byte[] { 2, 0, 0 }); // claims two entries but carries none
                writer.Write((ushort)SimExtraParamType.Light);
                writer.Write(light.Length);
                writer.Write(light);
            }

            Assert.True(SimMessages.TryReadExtraParams(stream.ToArray(), out var parameters));
            Assert.Null(parameters.RenderMaterial);
            Assert.NotNull(parameters.Light);
            Assert.Equal(20f, parameters.Light.Radius, 0.001f);
        }

        [Fact]
        public void QuantizedFullUpdateObjectDataIsDecoded()
        {
            var full = ObjectFull(41, s_objectId, Vector3.Zero, ObjectFlags.None);
            Assert.Equal(60, full[51]);
            const float Width = 256f;
            static ushort Code(float value, float lower, float upper)
            {
                return checked((ushort)MathF.Round((value - lower) / (upper - lower) * ushort.MaxValue));
            }

            var motion = new byte[32];
            BinaryPrimitives.WriteUInt16LittleEndian(motion.AsSpan(0), Code(100f, -0.5f * Width, 1.5f * Width));
            BinaryPrimitives.WriteUInt16LittleEndian(motion.AsSpan(2), Code(50f, -0.5f * Width, 1.5f * Width));
            BinaryPrimitives.WriteUInt16LittleEndian(motion.AsSpan(4), Code(30f, -Width, 4096f));
            for (var index = 3; index < 16; index++)
            {
                // Zero motion and an identity rotation (W = 1 at index 12).
                BinaryPrimitives.WriteUInt16LittleEndian(motion.AsSpan(index * 2), index == 12 ? ushort.MaxValue : (ushort)32768);
            }

            byte[] body = [.. full[..51], 32, .. motion, .. full[112..]];
            Assert.True(SimMessages.TryReadSceneObjects(new Packet(MessageId.ObjectUpdate, 1, body, 0, []), GridFixture.RegionHandle, out var objects));
            var row = Assert.Single(objects);
            Assert.NotNull(row.Position);
            Assert.Equal(100f, row.Position.Value.X, 0.01f);
            Assert.Equal(50f, row.Position.Value.Y, 0.01f);
            Assert.Equal(30f, row.Position.Value.Z, 0.05f);
            Assert.Equal(Vector3.Zero, row.Velocity);
            Assert.Equal(Vector3.Zero, row.AngularVelocity);
            Assert.Equal(Quaternion.Identity, row.Rotation);

            // The 8-bit form packs the same fields in 16 bytes.
            var narrow = new byte[16];
            narrow[0] = 128; // (128 / 255) * 512 - 128 = 129.0
            narrow[1] = 64;
            narrow[2] = 20;
            for (var index = 3; index < 16; index++)
            {
                narrow[index] = index == 12 ? (byte)255 : (byte)128;
            }

            byte[] narrowBody = [.. full[..51], 16, .. narrow, .. full[112..]];
            Assert.True(SimMessages.TryReadSceneObjects(new Packet(MessageId.ObjectUpdate, 1, narrowBody, 0, []), GridFixture.RegionHandle, out var narrowObjects));
            var narrowRow = Assert.Single(narrowObjects);
            Assert.Equal(128f / 255f * 512f - 128f, narrowRow.Position!.Value.X, 0.001f);
            Assert.Equal(Vector3.Zero, narrowRow.AngularVelocity);
        }

        [Fact]
        public async Task CacheMissesAreRetriedEvictedAndForgottenWhenTheSendFails()
        {
            var region = GridFixture.RegionHandle;
            var clock = new ManualClock();
            var sent = new List<uint>();
            var fail = false;
            var controller = new ObjectController(
                GridFixture.Login,
                () => Guid.Empty,
                CancellationToken.None,
                clock,
                (message, body, token) => Task.CompletedTask,
                (target, message, body, reliable, token) =>
                {
                    if (fail == true)
                    {
                        throw new InvalidOperationException("circuit closed");
                    }

                    lock (sent)
                    {
                        // RequestMultipleObjects: AgentData (32) + count, then (CacheMissType, ID) rows.
                        for (var index = 0; index < body[32]; index++)
                        {
                            sent.Add(BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(33 + index * 5 + 1)));
                        }
                    }

                    return Task.CompletedTask;
                },
                _ => { });

            async Task<uint[]> ProbeAsync(params uint[] localIds)
            {
                lock (sent)
                {
                    sent.Clear();
                }

                controller.Observe(new Packet(MessageId.ObjectUpdateCached, 1,
                    CachedObjects(region, [.. localIds.Select(id => (id, 1u, 0u))]), 0, []), region);
                await Task.Yield();
                lock (sent)
                {
                    return [.. sent];
                }
            }

            Assert.Equal(new uint[] { 5 }, await ProbeAsync(5));
            // Still outstanding: not requested twice within the retry window.
            Assert.Empty(await ProbeAsync(5));
            clock.Advance(TimeSpan.FromSeconds(6));
            Assert.Equal(new uint[] { 5 }, await ProbeAsync(5));

            // A failed send forgets the rows, so the next probe asks again at once.
            fail = true;
            Assert.Empty(await ProbeAsync(6));
            fail = false;
            Assert.Equal(new uint[] { 6 }, await ProbeAsync(6));

            // Filling the table (4096) never abandons the rest of a probe: the oldest entries make room.
            for (var batch = 0; batch < 17; batch++)
            {
                await ProbeAsync([.. Enumerable.Range(1000 + batch * 250, 250).Select(id => (uint)id)]);
                clock.Advance(TimeSpan.FromMilliseconds(10));
            }

            Assert.Equal(new uint[] { 90000, 90001 }, await ProbeAsync(90000, 90001));
        }

        [Fact]
        public void CachedRowsWhoseParentCannotResolveAreRequested()
        {
            var region = GridFixture.RegionHandle;
            var store = new MemoryObjectCacheStore();
            var child = new WorldObjectSnapshot(Guid.NewGuid(), region, 30, 29, Vector3.One, Quaternion.Identity, Vector3.One, ObjectFlags.None, null);
            store.Store(region, 30, crc: 7, child);
            var requested = 0;
            var controller = new ObjectController(
                GridFixture.Login,
                () => Guid.Empty,
                CancellationToken.None,
                TimeProvider.System,
                (message, body, token) => Task.CompletedTask,
                (target, message, body, reliable, token) =>
                {
                    Interlocked.Increment(ref requested);
                    return Task.CompletedTask;
                },
                _ => { },
                objectCache: store);

            // Parent 29 is neither live nor cached: a stale parent id must not restore the child.
            controller.Observe(new Packet(MessageId.ObjectUpdateCached, 1, CachedObjects(region, (30u, 7u, 0u)), 0, []), region);
            Assert.False(controller.TryGetObserved(child.Id, out _));
            Assert.Equal(1, Volatile.Read(ref requested));
            Assert.Equal(0, controller.ObjectCacheHits);

            // Once the parent's row is cached as well, the child restores locally.
            var parent = new WorldObjectSnapshot(Guid.NewGuid(), region, 29, 0, Vector3.One, Quaternion.Identity, Vector3.One, ObjectFlags.None, null);
            store.Store(region, 29, crc: 8, parent);
            var restoring = new ObjectController(
                GridFixture.Login,
                () => Guid.Empty,
                CancellationToken.None,
                TimeProvider.System,
                (message, body, token) => Task.CompletedTask,
                (target, message, body, reliable, token) => Task.CompletedTask,
                _ => { },
                objectCache: store);
            restoring.Observe(new Packet(MessageId.ObjectUpdateCached, 1, CachedObjects(region, (30u, 7u, 0u), (29u, 8u, 0u)), 0, []), region);
            Assert.True(restoring.TryGetObserved(child.Id, out _));
            Assert.True(restoring.TryGetObserved(parent.Id, out _));
            Assert.Equal(2, restoring.ObjectCacheHits);
        }
    }
}
