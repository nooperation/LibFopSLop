using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        private const int CubeFaceCount = 6;
        private const string SurfaceMediaUrl = "http://example.invalid/media";

        [Fact]
        public async Task SurfaceTextureEditSendsObjectImageAndRequiresPreservedFaceReadback()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            using var surfaces = client.Subscribe<ObjectSurfaceUpdatedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var receipts = surfaces.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var position = new Vector3(120, 130, 25);
                var original = CreateCubeFaces();
                var entry = SimTextureEntries.Encode(original);
                var ids = original.Select(face => face.TextureId).ToArray();
                var target = new Guid("00000000-0000-0000-0000-0000000000ff");
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, ObjectFlags.None, textureEntry: entry, mediaUrl: SurfaceMediaUrl));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var edit = client.Objects.SetSurfaceTextureAsync(s_objectId, 2, target, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object", textureIds: ids));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, position, ObjectFlags.None, textureEntry: entry, mediaUrl: SurfaceMediaUrl));
                var image = await grid.Simulator.ExpectAsync(MessageId.ObjectImage, token);
                Assert.True((image.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal((byte)1, image.Body[32]);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(image.Body.AsSpan(33)));
                var mediaLength = image.Body[37];
                Assert.Equal(SurfaceMediaUrl.Length + 1, mediaLength);
                Assert.Equal(SurfaceMediaUrl, Encoding.UTF8.GetString(image.Body.AsSpan(38, SurfaceMediaUrl.Length)));
                Assert.Equal(0, image.Body[38 + SurfaceMediaUrl.Length]);
                var textureOffset = 38 + mediaLength;
                var textureLength = BinaryPrimitives.ReadUInt16LittleEndian(image.Body.AsSpan(textureOffset));
                var sent = SimTextureEntries.Decode(image.Body.AsSpan(textureOffset + 2, textureLength), CubeFaceCount);
                Assert.Equal(target, sent[2].TextureId);
                for (var face = 0; face < CubeFaceCount; face++)
                {
                    if (face != 2)
                    {
                        Assert.Equal(original[face], sent[face]);
                    }
                }

                grid.Simulator.Ack(107, image.Sequence);
                var updated = SimTextureEntries.Encode(sent);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.False(edit.IsCompleted);
                grid.Simulator.Send(MessageId.ObjectUpdate, 108, ObjectFull(43, s_objectId, position, ObjectFlags.None, textureEntry: updated, mediaUrl: SurfaceMediaUrl));
                ids[2] = target;
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 109, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object", textureIds: ids));
                var surface = await edit;
                Assert.Equal((s_objectId, 2, target, CubeFaceCount), (surface.ObjectId, surface.Face, surface.TextureId, surface.FaceCount));
                Assert.True(await receipts.MoveNextAsync());
                Assert.Equal(surface, receipts.Current.Surface);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ReplaceSurfaceTextureSwapsEveryMatchingFaceInOneObjectImage()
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
                var oldId = new Guid("00000000-0000-0000-0000-0000000000a1");
                var newId = new Guid("00000000-0000-0000-0000-0000000000b2");
                var original = CreateCubeFaces();
                original[1] = original[1] with { TextureId = oldId };
                original[4] = original[4] with { TextureId = oldId };
                var entry = SimTextureEntries.Encode(original);
                var ids = original.Select(face => face.TextureId).ToArray();
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, ObjectFlags.None, textureEntry: entry, mediaUrl: SurfaceMediaUrl));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var edit = client.Objects.ReplaceSurfaceTextureAsync(s_objectId, oldId, newId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object", textureIds: ids));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, position, ObjectFlags.None, textureEntry: entry, mediaUrl: SurfaceMediaUrl));
                var image = await grid.Simulator.ExpectAsync(MessageId.ObjectImage, token);
                var mediaLength = image.Body[37];
                var textureOffset = 38 + mediaLength;
                var textureLength = BinaryPrimitives.ReadUInt16LittleEndian(image.Body.AsSpan(textureOffset));
                var sent = SimTextureEntries.Decode(image.Body.AsSpan(textureOffset + 2, textureLength), CubeFaceCount);
                for (var face = 0; face < CubeFaceCount; face++)
                {
                    Assert.Equal(face is 1 or 4 ? original[face] with { TextureId = newId } : original[face], sent[face]);
                }

                grid.Simulator.Ack(107, image.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 108, ObjectFull(43, s_objectId, position, ObjectFlags.None, textureEntry: SimTextureEntries.Encode(sent), mediaUrl: SurfaceMediaUrl));
                ids[1] = newId;
                ids[4] = newId;
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 109, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object", textureIds: ids));
                Assert.Equal(2, await edit);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task FullSurfaceFaceEditSendsEveryTextureEntryFieldAndReadsBack()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            using var faces = client.Subscribe<ObjectSurfaceFaceUpdatedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var receiptReader = faces.ReadAllAsync(token).GetAsyncEnumerator(token);
            var position = new Vector3(120, 130, 25);
            try
            {
                await grid.ConnectAsync(client, token);
                var original = CreateCubeFaces();
                var entry = SimTextureEntries.Encode(original);
                var ids = original.Select(face => face.TextureId).ToArray();
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, ObjectFlags.None, textureEntry: entry, mediaUrl: SurfaceMediaUrl));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);

                var reading = client.Objects.GetSurfaceFaceAsync(s_objectId, 1, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object", textureIds: ids));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, position, ObjectFlags.None, textureEntry: entry, mediaUrl: SurfaceMediaUrl));
                var read = await reading;
                Assert.Equal(original[1].TextureId, read.TextureId);
                Assert.Equal(original[1].Red, read.Red);

                var material = Guid.NewGuid();
                var replacement = new ObjectSurfaceFace(Guid.NewGuid(), 11, 22, 33, 44, 1.25f, 0.75f, -3, 4, 64, 0b1010_0101, 0b0000_0110, 77, material);
                var editing = client.Objects.SetSurfaceFaceAsync(s_objectId, 1, replacement, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 107, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object", textureIds: ids));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 108, ObjectFull(43, s_objectId, position, ObjectFlags.None, textureEntry: entry, mediaUrl: SurfaceMediaUrl));
                var image = await grid.Simulator.ExpectAsync(MessageId.ObjectImage, token);
                var mediaLength = image.Body[37];
                var textureOffset = 38 + mediaLength;
                var textureLength = BinaryPrimitives.ReadUInt16LittleEndian(image.Body.AsSpan(textureOffset));
                var sent = SimTextureEntries.Decode(image.Body.AsSpan(textureOffset + 2, textureLength), CubeFaceCount);
                Assert.Equal(replacement.TextureId, sent[1].TextureId);
                Assert.Equal((replacement.Red, replacement.Green, replacement.Blue, replacement.Alpha), (sent[1].Red, sent[1].Green, sent[1].Blue, sent[1].Alpha));
                Assert.Equal((replacement.ScaleS, replacement.ScaleT, replacement.OffsetS, replacement.OffsetT, replacement.Rotation),
                    (sent[1].ScaleS, sent[1].ScaleT, sent[1].OffsetS, sent[1].OffsetT, sent[1].Rotation));
                Assert.Equal((replacement.BumpShinyFullbright, replacement.MediaFlags, replacement.Glow, material),
                    (sent[1].BumpShinyFullbright, sent[1].MediaFlags, sent[1].Glow, sent[1].MaterialId));
                Assert.Equal(SurfaceMediaUrl, Encoding.UTF8.GetString(image.Body, 38, mediaLength - 1));

                grid.Simulator.Ack(109, image.Sequence);
                var updated = SimTextureEntries.Encode(sent);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 110, ObjectFull(43, s_objectId, position, ObjectFlags.None, textureEntry: updated, mediaUrl: SurfaceMediaUrl));
                var result = await editing;
                Assert.Equal(replacement, result);
                var receipt = await ExpectEventAsync<ObjectSurfaceFaceUpdatedEvent>(receiptReader, item => item.Face == 1);
                Assert.Equal((s_objectId, replacement), (receipt.ObjectId, receipt.FaceState));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("face")]
        [InlineData("child")]
        [InlineData("modify")]
        [InlineData("missing-entry")]
        [InlineData("malformed-entry")]
        public async Task SurfaceTextureEditRejectsUnsupportedInputsAndMissingEntries(string outcome)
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
                var original = CreateCubeFaces();
                var entry = SimTextureEntries.Encode(original);
                var ids = original.Select(face => face.TextureId).ToArray();
                var childId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                var target = outcome == "child" ? childId : s_objectId;
                var baseEntry = outcome == "missing-entry" ? null : entry;
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, ObjectFlags.None, textureEntry: baseEntry));
                if (outcome == "child")
                {
                    grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(44, childId, Vector3.UnitX, ObjectFlags.None, parentLocalId: 43, textureEntry: entry));
                }

                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == target);
                var face = outcome == "face" ? CubeFaceCount : 0;
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var edit = client.Objects.SetSurfaceTextureAsync(target, face, Guid.NewGuid(), cancellation.Token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 106, ObjectPropertiesBody(target, GridFixture.Agent, "Object", ownerMask: outcome == "modify" ? 0u : uint.MaxValue, textureIds: ids));
                if (outcome == "modify")
                {
                    Assert.Equal("ObjectNotModifiable", (await Assert.ThrowsAsync<ObjectException>(() => edit)).Code);
                    return;
                }
                if (outcome == "face")
                {
                    Assert.Equal("SurfaceTextureFaceOutOfRange", (await Assert.ThrowsAsync<ObjectException>(() => edit)).Code);
                    return;
                }

                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                var stateEntry = outcome switch
                {
                    "missing-entry" => null,
                    "malformed-entry" => new byte[8],
                    _ => entry,
                };
                var update = outcome == "child"
                    ? ObjectFull(44, target, Vector3.UnitX, ObjectFlags.None, parentLocalId: 43, textureEntry: stateEntry)
                    : ObjectFull(47, target, position, ObjectFlags.None, textureEntry: stateEntry);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, update);
                if (outcome == "child")
                {
                    var image = await grid.Simulator.ExpectAsync(MessageId.ObjectImage, token);
                    Assert.Equal(44u, BinaryPrimitives.ReadUInt32LittleEndian(image.Body.AsSpan(33)));
                    cancellation.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => edit);
                    return;
                }
                var expected = outcome switch
                {
                    "missing-entry" => "SurfaceTextureEntryUnavailable",
                    _ => "TextureEntryMalformed",
                };
                Assert.Equal(expected, (await Assert.ThrowsAsync<ObjectException>(() => edit)).Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SurfaceTextureEditReleasesAfterConfirmedReadbackAndTimesOutOtherwise()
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
                var original = CreateCubeFaces();
                var entry = SimTextureEntries.Encode(original);
                var ids = original.Select(face => face.TextureId).ToArray();
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, ObjectFlags.None, textureEntry: entry));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var edit = client.Objects.SetSurfaceTextureAsync(s_objectId, 1, new Guid("00000000-0000-0000-0000-0000000000ee"), token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object", textureIds: ids));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, position, ObjectFlags.None, textureEntry: entry));
                var image = await grid.Simulator.ExpectAsync(MessageId.ObjectImage, token);
                grid.Simulator.Ack(107, image.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 108, ObjectFull(43, s_objectId, position, ObjectFlags.None, textureEntry: entry));
                while (grid.Clock.HasOneShotTimer(TimeSpan.FromMilliseconds(200)) == false)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                grid.Clock.Advance(TimeSpan.FromSeconds(20));
                Assert.Equal("ObjectSurfaceReadbackTimeout", (await Assert.ThrowsAsync<ObjectException>(() => edit)).Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("negative-face")]
        [InlineData("empty-texture")]
        public async Task SurfaceTextureEditRejectsInvalidInputBeforeConnecting(string invalid)
        {
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            Assert.Throws<ArgumentOutOfRangeException>(() =>
            {
                _ = client.Objects.SetSurfaceTextureAsync(
                    s_objectId,
                    invalid == "negative-face" ? -2 : 0,
                    invalid == "empty-texture" ? Guid.Empty : Guid.NewGuid(),
                    TestContext.Current.CancellationToken);
            });
        }

        private static SimTextureFace[] CreateCubeFaces()
        {
            var faces = new SimTextureFace[6];
            for (var index = 0; index < faces.Length; index++)
            {
                faces[index] = new SimTextureFace(new Guid(0, 0, 0, [0, 0, 0, 0, 0, 0, 0, (byte)(index + 1)]),
                    (byte)(10 + index), (byte)(20 + index), (byte)(30 + index), 255,
                    1.0f + index, 2.0f - (index * 0.1f), (short)(index * 10), (short)(index * -10), (short)(index * 100),
                    (byte)index, (byte)(index + 1), (byte)(index + 2), new Guid(0, 0, 0, [0, 0, 0, 0, 0, 0, 0, (byte)(0x10 + index)]));
            }

            return faces;
        }
    }
}
