using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        private static readonly Guid s_objectId = new("12345678-1234-5678-1234-123456789abc");

        [Fact]
        public async Task ObjectCreationAndDeletionRequireSimulatorRepliesRatherThanAcks()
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
                var create = client.Objects.CreateAsync(new ObjectCreation(new Vector3(120, 130, 0))
                {
                    Placement = ObjectPlacement.Raycast,
                    RayStart = new Vector3(120, 130, 25),
                }, token);
                var add = await grid.Simulator.ExpectAsync(MessageId.ObjectAdd, token);
                Assert.Equal(144, add.Body.Length);
                Assert.Equal((byte)9, add.Body[48]);
                Assert.Equal((byte)ObjectMaterial.Wood, add.Body[49]);
                Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(add.Body.AsSpan(50)));
                Assert.Equal((byte)0, add.Body[77]);
                Assert.Equal(25f, BinaryPrimitives.ReadSingleLittleEndian(add.Body.AsSpan(86)));
                Assert.Equal(0f, BinaryPrimitives.ReadSingleLittleEndian(add.Body.AsSpan(98)));
                Assert.Equal(Convert.FromHexString("1001000000006464000000000000000000000000000000"), add.Body[54..77]);
                grid.Simulator.Ack(104, add.Sequence);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId);
                Assert.False(create.IsCompleted);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(44, s_objectId, new Vector3(120, 130, 25), ObjectFlags.CreateSelected | ObjectFlags.OwnedByYou));
                // This identity was already seen, so it must not become a new creation candidate.
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.LocalId == 44);
                Assert.False(create.IsCompleted);
                var createdId = Guid.Parse("abcdefab-cdef-abcd-efab-cdefabcdefab");
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, ObjectFull(45, createdId, new Vector3(120, 130, 25), ObjectFlags.CreateSelected));
                var select = await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                Assert.Equal(45u, BinaryPrimitives.ReadUInt32LittleEndian(select.Body.AsSpan(33)));
                Assert.False(create.IsCompleted);
                grid.Simulator.Send(MessageId.ObjectProperties, 108, ObjectPropertiesBody(createdId, GridFixture.Agent, "Object"));
                Assert.Equal(createdId, (await create).Id);
                await grid.Simulator.ExpectAsync(MessageId.ObjectDeselect, token);

                var delete = client.Objects.DeleteAsync(createdId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 109, ObjectPropertiesBody(createdId, GridFixture.Agent, "Object"));
                var deletion = await grid.Simulator.ExpectAsync(MessageId.ObjectDelete, token);
                Assert.Equal((byte)0, deletion.Body[32]);
                Assert.Equal((byte)1, deletion.Body[33]);
                Assert.Equal(45u, BinaryPrimitives.ReadUInt32LittleEndian(deletion.Body.AsSpan(34)));
                grid.Simulator.Ack(110, deletion.Sequence);
                Assert.False(delete.IsCompleted);
                grid.Simulator.Send(MessageId.KillObject, 111, [1, 45, 0, 0, 0]);
                await delete;
                var removed = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == createdId && update.Change == SceneChange.Removed);
                Assert.Equal(createdId, removed.Object.Id);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, ObjectFull(45, createdId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                grid.Simulator.Send(MessageId.StartPingCheck, 112, [1, 0, 0, 0, 0]);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.DoesNotContain(client.Objects.GetObserved(), item => item.Id == createdId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectEditsRejectOtherOwnersAndWaitForMatchingMetadataReadback()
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
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var rejected = client.Objects.SetNameAsync(s_objectId, "Renamed", token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, Guid.NewGuid(), "Object"));
                Assert.Equal("ObjectNotOwned", (await Assert.ThrowsAsync<ObjectException>(() => rejected)).Code);
                await grid.Simulator.ExpectAsync(MessageId.ObjectDeselect, token);

                var rename = client.Objects.SetNameAsync(s_objectId, "Renamed", token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 106, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                var write = await grid.Simulator.ExpectAsync(MessageId.ObjectName, token);
                Assert.Equal("Renamed\0", Encoding.UTF8.GetString(write.Body.AsSpan(38)));
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 107, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.ObjectDeselect, token);
                Assert.False(rename.IsCompleted);
                while (grid.Clock.TimerCount < 3)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                grid.Clock.Advance(TimeSpan.FromMilliseconds(200));
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 108, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Renamed"));
                Assert.Equal("Renamed", (await rename).Name);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectCreationTimeoutNeverResendsTheMutationOrReportsSuccess()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var failures = client.Subscribe<ObjectOperationUnconfirmedEvent>();
            await using var reader = failures.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var create = client.Objects.CreateAsync(new ObjectCreation(new Vector3(120, 130, 25)), token);
                var add = await grid.Simulator.ExpectAsync(MessageId.ObjectAdd, token);
                grid.Simulator.Ack(104, add.Sequence);
                while (grid.Clock.TimerCount < 2)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                grid.Clock.Advance(TimeSpan.FromSeconds(21));
                Assert.Equal("ObjectCreationTimeout", (await Assert.ThrowsAsync<ObjectException>(() => create)).Code);
                Assert.Equal("ObjectCreationTimeout", (await ExpectEventAsync<ObjectOperationUnconfirmedEvent>(reader, update => update.Operation == "Create")).Code);
                Assert.Empty(client.Objects.GetObserved());
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LocalIdReuseCannotBeMistakenForConfirmedObjectDeletion()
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
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var delete = client.Objects.DeleteAsync(s_objectId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.ObjectDelete, token);
                var replacement = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, replacement, new Vector3(120, 130, 25), ObjectFlags.None));
                Assert.Equal("ObjectIdentityReplaced", (await Assert.ThrowsAsync<ObjectException>(() => delete)).Code);
                var observed = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == replacement);
                Assert.Equal(SceneChange.Added, observed.Change);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void ObjectPropertiesRejectMalformedPagesWithoutPublishingPartialRows()
        {
            var first = ObjectPropertiesBody(s_objectId, GridFixture.Agent, "First", textureId: GridFixture.Session);
            var secondId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
            var second = ObjectPropertiesBody(secondId, GridFixture.Agent, "Second");
            byte[] complete = [2, .. first[1..], .. second[1..]];
            Assert.True(SimMessages.TryReadObjectProperties(complete, out var properties));
            Assert.Equal([s_objectId, secondId], properties.Select(item => item.Id));
            Assert.Equal([GridFixture.Session], properties[0].TextureIds);
            Assert.False(SimMessages.TryReadObjectProperties(complete[..^1], out var partial));
            Assert.Empty(partial);
            Assert.False(SimMessages.TryReadObjectProperties([.. complete, 0], out var trailing));
            Assert.Empty(trailing);
        }

        private static byte[] ObjectFull(byte localId, Guid id, Vector3 position, ObjectFlags flags, Vector3? scale = null, Quaternion? rotation = null,
            ObjectMaterial material = ObjectMaterial.Wood, PrimitiveKind kind = PrimitiveKind.Cube, uint parentLocalId = 0, ObjectClickAction clickAction = ObjectClickAction.Touch,
            byte[]? textureEntry = null, string? mediaUrl = null, byte[]? shapeBytes = null, byte[]? extraParams = null)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            var fixedBody = new byte[224];
            BinaryPrimitives.WriteUInt64LittleEndian(fixedBody, GridFixture.RegionHandle);
            fixedBody[10] = 1;
            fixedBody[11] = localId;
            id.TryWriteBytes(fixedBody.AsSpan(16), bigEndian: true, out _);
            fixedBody[36] = 9;
            fixedBody[37] = (byte)material;
            fixedBody[38] = (byte)clickAction;
            var dimensions = scale ?? new Vector3(0.5f);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(39), dimensions.X);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(43), dimensions.Y);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(47), dimensions.Z);
            fixedBody[51] = 60;
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(52), position.X);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(56), position.Y);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(60), position.Z);
            var orientation = rotation ?? Quaternion.Identity;
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(88), orientation.X);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(92), orientation.Y);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(96), orientation.Z);
            BinaryPrimitives.WriteUInt32LittleEndian(fixedBody.AsSpan(116), (uint)flags);
            BinaryPrimitives.WriteUInt32LittleEndian(fixedBody.AsSpan(112), parentLocalId);
            var shape = Convert.FromHexString("1001000000006464000000000000000000000000000000");
            shape[0] = kind is PrimitiveKind.Sphere or PrimitiveKind.Torus ? (byte)0x20 : (byte)0x10;
            shape[1] = kind switch
            {
                PrimitiveKind.Cube => 1,
                PrimitiveKind.Sphere => 5,
                _ => 0,
            };
            shape[7] = kind == PrimitiveKind.Torus ? (byte)175 : (byte)100;
            if (shapeBytes is { Length: 23 } supplied)
            {
                shape = supplied;
            }

            shape.CopyTo(fixedBody, 120);
            writer.Write(fixedBody.AsSpan(0, 143));
            var faces = textureEntry ?? [];
            writer.Write(checked((ushort)faces.Length));
            writer.Write(faces);
            writer.Write((byte)0); // TextureAnim
            writer.Write((ushort)0); // NameValue
            writer.Write((ushort)0); // Data
            writer.Write((byte)0); // Text
            writer.Write(new byte[4]); // TextColor
            WriteVariableString(writer, mediaUrl ?? "");
            writer.Write((byte)0); // PSBlock
            if (extraParams is null)
            {
                writer.Write((byte)0); // ExtraParams
            }
            else
            {
                writer.Write((byte)extraParams.Length); // ExtraParams Variable 1
                writer.Write(extraParams);
            }
            writer.Write(new byte[66]); // Sound, owner, gain, flags, radius, joint data
            return stream.ToArray();
        }

        private static void WriteVariableString(BinaryWriter writer, string value)
        {
            if (value.Length == 0)
            {
                writer.Write((byte)0);
                return;
            }

            var bytes = Encoding.UTF8.GetBytes(value + "\0");
            writer.Write(checked((byte)bytes.Length));
            writer.Write(bytes);
        }

        private static byte[] ObjectPropertiesBody(Guid id, Guid owner, string name, Guid? textureId = null, uint nextOwnerMask = uint.MaxValue, uint ownerMask = uint.MaxValue,
            byte saleType = 0, int salePrice = 0, Guid[]? textureIds = null, Guid? group = null, uint category = 0)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write((byte)1);
            writer.Write(id.ToByteArray(bigEndian: true));
            writer.Write(owner.ToByteArray(bigEndian: true));
            writer.Write(owner.ToByteArray(bigEndian: true));
            writer.Write((group ?? Guid.Empty).ToByteArray(bigEndian: true));
            writer.Write(0UL);
            for (var mask = 0; mask < 5; mask++)
            {
                var value = mask switch
                {
                    1 => ownerMask,
                    4 => nextOwnerMask,
                    _ => uint.MaxValue,
                };
                writer.Write(value);
            }

            writer.Write(0);
            writer.Write(saleType);
            writer.Write(salePrice);
            writer.Write(new byte[3]);
            writer.Write(category);
            writer.Write((short)1);
            writer.Write(new byte[64]);
            foreach (var text in new[] { name, "", "", "" })
            {
                var bytes = Encoding.UTF8.GetBytes(text + "\0");
                writer.Write(checked((byte)bytes.Length));
                writer.Write(bytes);
            }

            if (textureIds is { Length: > 0 } faces)
            {
                writer.Write(checked((byte)(faces.Length * 16)));
                foreach (var face in faces)
                {
                    writer.Write(face.ToByteArray(bigEndian: true));
                }
            }
            else if (textureId is { } texture)
            {
                writer.Write((byte)16);
                writer.Write(texture.ToByteArray(bigEndian: true));
            }
            else
            {
                writer.Write((byte)0);
            }

            return stream.ToArray();
        }
    }
}
