using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task IncomingObjectImageMergesOneFaceAndPreservesTheOthers()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            var position = new Vector3(120, 130, 25);
            try
            {
                await grid.ConnectAsync(client, token);
                var original = CreateCubeFaces();
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, ObjectFlags.None, textureEntry: SimTextureEntries.Encode(original)));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);

                var replacement = new SimTextureFace(
                    new Guid("00000000-0000-0000-0000-0000000000fe"),
                    11,
                    22,
                    33,
                    44,
                    3.5f,
                    0.5f,
                    120,
                    -240,
                    300,
                    0b1110_0101,
                    0b0000_0010,
                    200,
                    new Guid("00000000-0000-0000-0000-0000000000fd"));
                grid.Simulator.Send(MessageId.ObjectImage, 105, SimMessages.ObjectImage(
                    GridFixture.Agent,
                    GridFixture.Session,
                    43,
                    "",
                    SingleFaceEntry(2, replacement)));

                var updated = await ExpectEventAsync<ObjectChangedEvent>(reader,
                    item => item.Change == SceneChange.Updated && item.Object.Id == s_objectId);
                Assert.NotNull(updated.Object.TextureEntry);
                var faces = SimTextureEntries.Decode(updated.Object.TextureEntry!, CubeFaceCount);
                Assert.Equal(replacement, faces[2]);
                for (var face = 0; face < CubeFaceCount; face++)
                {
                    if (face != 2)
                    {
                        Assert.Equal(original[face], faces[face]);
                    }
                }

                var observed = client.Objects.GetObserved().Single(item => item.Id == s_objectId);
                Assert.Equal(replacement, SimTextureEntries.Decode(observed.TextureEntry!, CubeFaceCount)[2]);

                // A full packed entry (what some simulators send) replaces every face.
                var whole = CreateCubeFaces();
                whole[0] = replacement with { TextureId = Guid.NewGuid() };
                whole[5] = replacement with { Red = 99 };
                grid.Simulator.Send(MessageId.ObjectImage, 106, SimMessages.ObjectImage(
                    GridFixture.Agent,
                    GridFixture.Session,
                    43,
                    "http://example.invalid/media",
                    SimTextureEntries.Encode(whole)));
                var wholeUpdate = await ExpectEventAsync<ObjectChangedEvent>(reader,
                    item => item.Change == SceneChange.Updated && item.Object.Id == s_objectId);
                Assert.Equal(whole, SimTextureEntries.Decode(wholeUpdate.Object.TextureEntry!, CubeFaceCount));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task IncomingObjectImageIgnoresUnknownObjectsAndMalformedBodies()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            var position = new Vector3(120, 130, 25);
            var replacement = new SimTextureFace(Guid.NewGuid(), 1, 2, 3, 4, 1, 1, 0, 0, 0, 0, 0, 0, Guid.Empty);
            try
            {
                await grid.ConnectAsync(client, token);
                var original = CreateCubeFaces();
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, ObjectFlags.None, textureEntry: SimTextureEntries.Encode(original)));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);

                grid.Simulator.Send(MessageId.ObjectImage, 105, SimMessages.ObjectImage(
                    GridFixture.Agent, GridFixture.Session, 99, "", SingleFaceEntry(0, replacement)));
                await AssertNoObjectChangedEventAsync(changes, token);

                grid.Simulator.Send(MessageId.ObjectImage, 106, new byte[] { 1, 2, 3, 4, 5 });
                await AssertNoObjectChangedEventAsync(changes, token);

                var observed = client.Objects.GetObserved().Single(item => item.Id == s_objectId);
                Assert.Equal(original, SimTextureEntries.Decode(observed.TextureEntry!, CubeFaceCount));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static async Task AssertNoObjectChangedEventAsync(EventSubscription<ObjectChangedEvent> changes, CancellationToken token)
        {
            using var quiet = CancellationTokenSource.CreateLinkedTokenSource(token);
            quiet.CancelAfter(TimeSpan.FromMilliseconds(150));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => changes.ReadAsync(quiet.Token).AsTask());
        }

        /// <summary>Packs a single face with the ObjectImage face header, mirroring LLTextureEntry::pack.</summary>
        private static byte[] SingleFaceEntry(int face, SimTextureFace value)
        {
            var entry = new byte[54];
            entry[0] = checked((byte)face);
            value.TextureId.TryWriteBytes(entry.AsSpan(1), bigEndian: true, out _);
            entry[17] = value.Red;
            entry[18] = value.Green;
            entry[19] = value.Blue;
            entry[20] = value.Alpha;
            BinaryPrimitives.WriteSingleLittleEndian(entry.AsSpan(21), value.ScaleS);
            BinaryPrimitives.WriteSingleLittleEndian(entry.AsSpan(25), value.ScaleT);
            BinaryPrimitives.WriteInt16LittleEndian(entry.AsSpan(29), value.OffsetS);
            BinaryPrimitives.WriteInt16LittleEndian(entry.AsSpan(31), value.OffsetT);
            BinaryPrimitives.WriteInt16LittleEndian(entry.AsSpan(33), value.Rotation);
            entry[35] = value.BumpShinyFullbright;
            entry[36] = value.MediaFlags;
            entry[37] = value.Glow;
            value.MaterialId.TryWriteBytes(entry.AsSpan(38), bigEndian: true, out _);
            return entry;
        }
    }
}
