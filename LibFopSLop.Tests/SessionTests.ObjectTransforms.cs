using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ObjectTransformUsesViewerFieldOrderAndRequiresMatchingFullStateReadback()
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
                var original = new Vector3(120, 130, 25);
                var position = original + Vector3.UnitX;
                var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
                var scale = new Vector3(0.75f);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, original, ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var edit = client.Objects.SetTransformAsync(s_objectId, new ObjectTransform(position, Quaternion.Negate(rotation), scale) { UniformScale = true }, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                var update = await grid.Simulator.ExpectAsync(MessageId.MultipleObjectUpdate, token);
                Assert.Equal(63, update.Body.Length);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(33)));
                Assert.Equal((byte)29, update.Body[37]);
                Assert.Equal((byte)24, update.Body[38]);
                Assert.Equal(position.X, BinaryPrimitives.ReadSingleLittleEndian(update.Body.AsSpan(39)));
                Assert.Equal(position.Y, BinaryPrimitives.ReadSingleLittleEndian(update.Body.AsSpan(43)));
                Assert.Equal(position.Z, BinaryPrimitives.ReadSingleLittleEndian(update.Body.AsSpan(47)));
                Assert.Equal(scale.X, BinaryPrimitives.ReadSingleLittleEndian(update.Body.AsSpan(51)));
                grid.Simulator.Ack(106, update.Sequence);
                var rotate = await grid.Simulator.ExpectAsync(MessageId.MultipleObjectUpdate, token);
                Assert.Equal(51, rotate.Body.Length);
                Assert.Equal((byte)10, rotate.Body[37]);
                Assert.Equal((byte)12, rotate.Body[38]);
                Assert.Equal(rotation.Z, BinaryPrimitives.ReadSingleLittleEndian(rotate.Body.AsSpan(47)), 5);
                grid.Simulator.Ack(107, rotate.Sequence);
                var refresh = await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.Equal(38, refresh.Body.Length);
                Assert.Equal((byte)0, refresh.Body[33]);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(refresh.Body.AsSpan(34)));
                Assert.False(edit.IsCompleted);
                grid.Simulator.Send(MessageId.ObjectUpdate, 108, ObjectFull(43, s_objectId, original, ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Position == original && value.Object.Properties is not null);
                Assert.False(edit.IsCompleted);
                while (grid.Clock.HasOneShotTimer(TimeSpan.FromMilliseconds(200)) == false)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                grid.Clock.Advance(TimeSpan.FromMilliseconds(200));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 109, ObjectFull(43, s_objectId, position, ObjectFlags.None, scale, rotation));
                var confirmed = await edit;
                Assert.Equal(position, confirmed.Position);
                Assert.Equal(scale, confirmed.Scale);
                Assert.True(MathF.Abs(Quaternion.Dot(rotation, confirmed.Rotation!.Value)) > 0.999999f);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task RootTransformUsesEffectiveModifyRightsWithoutAnOwnerOnlyGate()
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
                var original = new Vector3(120, 130, 25);
                var moved = original + Vector3.UnitY;
                var scale = Vector3.One;
                // The update says the agent has effective modify rights (for example through the active
                // group) but not ownership. SetTransformAsync must not demand a property round-trip.
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, original, ObjectFlags.CanModify, scale));
                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == s_objectId);

                var edit = client.Objects.SetTransformAsync(s_objectId, new ObjectTransform(moved, Quaternion.Identity, scale), token);
                var update = await grid.Simulator.ExpectAsync(MessageId.MultipleObjectUpdate, token);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(33)));
                grid.Simulator.Ack(105, update.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.False(edit.IsCompleted);
                // The first readback still shows the old transform, so SetTransformAsync waits one
                // retry interval before asking again.
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, original, ObjectFlags.CanModify, scale));
                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == s_objectId);
                while (grid.Clock.HasOneShotTimer(TimeSpan.FromMilliseconds(200)) == false)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                grid.Clock.Advance(TimeSpan.FromMilliseconds(200));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, ObjectFull(43, s_objectId, moved, ObjectFlags.CanModify, scale));
                var confirmed = await edit;
                Assert.Equal(moved, confirmed.Position);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task PositionOnlyTransformUsesMoveRightsWithoutAModifyGate()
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
                var original = new Vector3(120, 130, 25);
                var moved = original + Vector3.UnitZ;
                // Move rights without modify: the simulator sets FLAGS_OBJECT_MOVE for this case.
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, original, ObjectFlags.CanMove));
                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == s_objectId);

                var edit = client.Objects.SetTransformAsync(s_objectId, new ObjectTransform(Position: moved), token);
                var update = await grid.Simulator.ExpectAsync(MessageId.MultipleObjectUpdate, token);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(33)));
                Assert.Equal(9, update.Body[37]); // UPD_POSITION | UPD_LINKED_SETS
                Assert.Equal(12, update.Body[38]);
                Assert.Equal(moved.X, BinaryPrimitives.ReadSingleLittleEndian(update.Body.AsSpan(39)));
                grid.Simulator.Ack(105, update.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.False(edit.IsCompleted);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, moved, ObjectFlags.CanMove));
                var confirmed = await edit;
                Assert.Equal(moved, confirmed.Position);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task NewerTerseTransformPreservesOlderFullMetadataAndCannotResurrectKilledObjects()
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
                var original = new Vector3(120, 130, 25);
                var position = original + Vector3.UnitX;
                var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
                var scale = new Vector3(0.75f);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, original, ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                grid.Simulator.Send(MessageId.ImprovedTerseObjectUpdate, 107, ObjectTerse(43, position, rotation, velocity: new Vector3(1.5f, 0f, -2f), acceleration: new Vector3(0f, 0.5f, 0f)));
                var moved = await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Change == SceneChange.Moved);
                Assert.Equal(position, moved.Object.Position);
                Assert.True(MathF.Abs(Quaternion.Dot(rotation, moved.Object.Rotation!.Value)) > 0.999999f);
                Assert.Equal(1.5f, moved.Object.Velocity!.Value.X, 0.01f);
                Assert.Equal(0f, moved.Object.Velocity.Value.Y, 0.01f);
                Assert.Equal(-2f, moved.Object.Velocity.Value.Z, 0.01f);
                Assert.Equal(0.5f, moved.Object.Acceleration!.Value.Y, 0.01f);
                Assert.Equal(0f, moved.Object.AngularVelocity!.Value.X, 0.01f);
                grid.Simulator.Send(MessageId.KillObject, 105, [1, 43, 0, 0, 0]);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, original, ObjectFlags.OwnedByYou, scale));
                var merged = await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Scale == scale);
                // KillObject removed the old row; the later full update creates a fresh object with its own transform.
                Assert.Equal(original, merged.Object.Position);
                Assert.Equal(Quaternion.Identity, merged.Object.Rotation);
                Assert.Equal(Vector3.Zero, merged.Object.Velocity);
                Assert.Equal(Vector3.Zero, merged.Object.Acceleration);
                Assert.Equal(Vector3.Zero, merged.Object.AngularVelocity);
                Assert.Equal(ObjectFlags.OwnedByYou, merged.Object.Flags);
                grid.Simulator.Send(MessageId.KillObject, 108, [1, 43, 0, 0, 0]);
                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Change == SceneChange.Removed);
                grid.Simulator.Send(MessageId.ImprovedTerseObjectUpdate, 109, ObjectTerse(43, original, Quaternion.Identity));
                grid.Simulator.Send(MessageId.StartPingCheck, 110, [1, 0, 0, 0, 0]);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.Empty(client.Objects.GetObserved());
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task FullUpdateMotionReplacesEarlierTerseMotion()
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
                grid.Simulator.Send(
                    MessageId.ObjectUpdate,
                    104,
                    ObjectFull(
                        43,
                        s_objectId,
                        position,
                        ObjectFlags.None,
                        velocity: new Vector3(1, 2, 3),
                        acceleration: new Vector3(0.5f, 0, 0),
                        angularVelocity: new Vector3(0, 0, 1)));
                var initial = await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == s_objectId);
                Assert.Equal(new Vector3(1, 2, 3), initial.Object.Velocity);
                Assert.Equal(new Vector3(0.5f, 0, 0), initial.Object.Acceleration);
                Assert.Equal(new Vector3(0, 0, 1), initial.Object.AngularVelocity);

                grid.Simulator.Send(
                    MessageId.ImprovedTerseObjectUpdate,
                    105,
                    ObjectTerse(43, position, Quaternion.Identity, velocity: new Vector3(4, 5, 6), acceleration: new Vector3(0, 0, 0.25f), angularVelocity: new Vector3(0, 0, 2)));
                var terse = await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == s_objectId
                    && item.Object.Velocity is { } velocity && MathF.Abs(velocity.X - 4) < 0.01f);
                Assert.Equal(5f, terse.Object.Velocity!.Value.Y, 0.01f);
                Assert.Equal(6f, terse.Object.Velocity.Value.Z, 0.01f);
                Assert.Equal(0.25f, terse.Object.Acceleration!.Value.Z, 0.01f);

                var moved = position + Vector3.UnitY;
                grid.Simulator.Send(
                    MessageId.ObjectUpdate,
                    106,
                    ObjectFull(
                        43,
                        s_objectId,
                        moved,
                        ObjectFlags.None,
                        velocity: new Vector3(-1, -2, -3),
                        acceleration: new Vector3(0.25f, 0, 0),
                        angularVelocity: new Vector3(-0.5f, 0, 0)));
                var full = await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == s_objectId && item.Object.Position == moved);
                Assert.Equal(new Vector3(-1, -2, -3), full.Object.Velocity);
                Assert.Equal(new Vector3(0.25f, 0, 0), full.Object.Acceleration);
                Assert.Equal(new Vector3(-0.5f, 0, 0), full.Object.AngularVelocity);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task FullUpdateAppliesAttachmentStateAndNameValuePairs()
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
                var attachItem = Guid.Parse("eeee2222-3333-4444-5555-666666666666");
                var nameValues = $"Name STRING RW S Crate\nAttachItemID STRING RW S {attachItem:D}\n"
                    + "RO STRING R S fixed\nRO STRING RW S changed\nDesc STRING RW S hello world";
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None, state: 5, nameValues: nameValues));
                var update = await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == s_objectId);
                Assert.Equal((byte)5, update.Object.AttachmentState);
                Assert.NotNull(update.Object.NameValues);
                Assert.Equal("Crate", update.Object.NameValues["Name"]);
                Assert.Equal(attachItem.ToString("D"), update.Object.NameValues["AttachItemID"]);
                Assert.Equal("fixed", update.Object.NameValues["RO"]);
                Assert.Equal("hello world", update.Object.NameValues["Desc"]);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task NameValuePairMessagesAddReplaceAndRemoveObservedPairs()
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
                grid.Simulator.Send(MessageId.ObjectUpdate, 120, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None, nameValues: "Name STRING RW S Before\nRO STRING R S fixed"));
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == s_objectId);
                var observed = client.Objects.GetObserved().Single(item => item.Id == s_objectId);
                Assert.Contains("RO", observed.ReadOnlyNameValues!);

                grid.Simulator.Send(MessageId.NameValuePair, 121, NameValueBody(s_objectId, "Name STRING RW S After", "RO STRING RW S changed", "New STRING RW S value with spaces"));
                var updated = await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == s_objectId
                    && item.Object.NameValues?["Name"] == "After");
                Assert.Equal("fixed", updated.Object.NameValues!["RO"]);
                Assert.Equal("value with spaces", updated.Object.NameValues["New"]);
                Assert.Contains("RO", updated.Object.ReadOnlyNameValues!);

                grid.Simulator.Send(MessageId.RemoveNameValuePair, 122, NameValueBody(s_objectId, "New"));
                var removed = await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == s_objectId
                    && item.Object.NameValues?.ContainsKey("New") == false);
                Assert.Equal("After", removed.Object.NameValues!["Name"]);

                var malformed = NameValueBody(s_objectId, "Name STRING RW S Broken");
                grid.Simulator.Send(MessageId.NameValuePair, 123, malformed[..^1]);
                grid.Simulator.Send(MessageId.NameValuePair, 124, NameValueBody(Guid.NewGuid(), "Other STRING RW S ignored"));
                grid.Simulator.Send(MessageId.StartPingCheck, 125, [1, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.Equal("After", client.Objects.GetObserved().Single(item => item.Id == s_objectId).NameValues!["Name"]);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task NameValuePairsApplyToTrackedAvatars()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var avatars = client.Subscribe<AvatarChangedEvent>();
            await using var reader = avatars.ReadAllAsync(token).GetAsyncEnumerator(token);
            var avatarId = Guid.Parse("aaaa1111-2222-3333-4444-555555555555");
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, SeatedAvatarBody(avatarId, 0, localId: 52));
                await ExpectEventAsync<AvatarChangedEvent>(reader, item => item.Entity.Id == avatarId);

                grid.Simulator.Send(MessageId.NameValuePair, 105, NameValueBody(avatarId, "Title STRING RW S Greeter", "RO STRING R S fixed"));
                var updated = await ExpectEventAsync<AvatarChangedEvent>(reader, item => item.Entity.Id == avatarId && item.Entity.NameValues is not null);
                Assert.Equal("Greeter", updated.Entity.NameValues!["Title"]);
                Assert.Contains("RO", updated.Entity.ReadOnlyNameValues!);

                grid.Simulator.Send(MessageId.RemoveNameValuePair, 106, NameValueBody(avatarId, "Title"));
                var removed = await ExpectEventAsync<AvatarChangedEvent>(reader, item => item.Entity.Id == avatarId && item.Entity.NameValues?.ContainsKey("Title") == false);
                Assert.Equal("fixed", removed.Entity.NameValues!["RO"]);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task TerseTextureEntryUpdatesTheObservedSnapshot()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            byte[] textureEntry = [0x00, 0x01, 0x02, 0x03, 0x04];
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == s_objectId);
                grid.Simulator.Send(MessageId.ImprovedTerseObjectUpdate, 105, ObjectTerse(43, new Vector3(121, 130, 25), Quaternion.Identity, textureEntry: textureEntry));
                var updated = await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == s_objectId && item.Object.TextureEntry is not null);
                Assert.Equal(textureEntry, updated.Object.TextureEntry);
                Assert.Equal(textureEntry, client.Objects.GetObserved().Single(item => item.Id == s_objectId).TextureEntry);

                // A terse row without the texture field preserves the last entry.
                grid.Simulator.Send(MessageId.ImprovedTerseObjectUpdate, 106, ObjectTerse(43, new Vector3(122, 130, 25), Quaternion.Identity));
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Position == new Vector3(122, 130, 25));
                Assert.Equal(textureEntry, client.Objects.GetObserved().Single(item => item.Id == s_objectId).TextureEntry);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void NameValuePairReaderValidatesTheTaskAndStringRows()
        {
            Assert.True(SimMessages.TryReadNameValuePairMessage(NameValueBody(s_objectId, "A STRING RW S one", "B STRING R S two"), out var id, out var pairs));
            Assert.Equal(s_objectId, id);
            Assert.Equal(new[] { "A STRING RW S one", "B STRING R S two" }, pairs);
            var valid = NameValueBody(s_objectId, "A STRING RW S one");
            Assert.False(SimMessages.TryReadNameValuePairMessage(valid[..^1], out _, out _));
            Assert.False(SimMessages.TryReadNameValuePairMessage([.. valid, 0], out _, out _));
        }

        private static byte[] NameValueBody(Guid objectId, params string[] pairs)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(objectId.ToByteArray(bigEndian: true));
            writer.Write(checked((byte)pairs.Length));
            foreach (var pair in pairs)
            {
                var bytes = Encoding.UTF8.GetBytes(pair + "\0");
                writer.Write(checked((ushort)bytes.Length));
                writer.Write(bytes);
            }

            return stream.ToArray();
        }

        private static byte[] ObjectTerse(uint localId, Vector3 position, Quaternion rotation,
            Vector3? velocity = null, Vector3? acceleration = null, Vector3? angularVelocity = null,
            ulong regionHandle = GridFixture.RegionHandle, byte[]? textureEntry = null, byte state = 0, Vector4? footPlane = null)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(regionHandle);
            writer.Write((ushort)0);
            writer.Write((byte)1);
            // Avatar rows add the 16-byte CollisionPlane after the IsAvatar byte.
            writer.Write((byte)(footPlane is null ? 44 : 60));
            writer.Write(localId);
            writer.Write(state);
            writer.Write(footPlane is not null);
            if (footPlane is { } plane)
            {
                writer.Write(plane.X);
                writer.Write(plane.Y);
                writer.Write(plane.Z);
                writer.Write(plane.W);
            }

            writer.Write(position.X);
            writer.Write(position.Y);
            writer.Write(position.Z);
            WritePackedVector(writer, velocity ?? Vector3.Zero, 128f);
            WritePackedVector(writer, acceleration ?? Vector3.Zero, 64f);
            foreach (var component in new[] { rotation.X, rotation.Y, rotation.Z, rotation.W })
            {
                writer.Write(checked((ushort)MathF.Round((component + 1) * 0.5f * ushort.MaxValue)));
            }

            WritePackedVector(writer, angularVelocity ?? Vector3.Zero, 64f);
            if (textureEntry is not null)
            {
                // The terse TextureEntry field is an LLDataPacker binary block: S32 length, then the entry.
                writer.Write(checked((ushort)(textureEntry.Length + sizeof(int))));
                writer.Write(textureEntry.Length);
                writer.Write(textureEntry);
            }
            else
            {
                writer.Write((ushort)0);
            }

            return stream.ToArray();
        }

        /// <summary>Inverse of LLQuantize::U16_to_F32 as unpackUpdate uses it for terse motion fields.</summary>
        private static void WritePackedVector(BinaryWriter writer, Vector3 value, float limit)
        {
            writer.Write(Quantize(value.X, limit));
            writer.Write(Quantize(value.Y, limit));
            writer.Write(Quantize(value.Z, limit));
        }

        private static ushort Quantize(float value, float limit)
        {
            return checked((ushort)Math.Clamp(MathF.Round((value + limit) / (2f * limit) * ushort.MaxValue), 0f, ushort.MaxValue));
        }
    }
}
