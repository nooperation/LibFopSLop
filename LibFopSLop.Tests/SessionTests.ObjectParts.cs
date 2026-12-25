using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task LinkedPartTransformUsesChildLocalIdWithoutLinkedSetAndRequiresParentRetention()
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
                var childId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                var rootPosition = new Vector3(120, 130, 25);
                var original = new Vector3(1, 2, 0.5f);
                var child = ObjectFull(44, childId, original, ObjectFlags.None, parentLocalId: 43);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, rootPosition, ObjectFlags.None));
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, child);
                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == childId);
                var position = new Vector3(-1.5f, 2, 1);
                var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4);
                var scale = new Vector3(1.25f);
                var edit = client.Objects.SetPartTransformAsync(childId, new ObjectPartTransform(position, rotation, scale), token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 106, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root"));
                var update = await grid.Simulator.ExpectAsync(MessageId.MultipleObjectUpdate, token);
                Assert.Equal(63, update.Body.Length);
                Assert.Equal((byte)1, update.Body[32]);
                Assert.Equal(44u, BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(33)));
                Assert.Equal((byte)5, update.Body[37]);
                Assert.Equal((byte)24, update.Body[38]);
                Assert.Equal(position.X, BinaryPrimitives.ReadSingleLittleEndian(update.Body.AsSpan(39)));
                Assert.Equal(position.Y, BinaryPrimitives.ReadSingleLittleEndian(update.Body.AsSpan(43)));
                Assert.Equal(position.Z, BinaryPrimitives.ReadSingleLittleEndian(update.Body.AsSpan(47)));
                Assert.Equal(scale.X, BinaryPrimitives.ReadSingleLittleEndian(update.Body.AsSpan(51)));
                Assert.Equal(scale.Y, BinaryPrimitives.ReadSingleLittleEndian(update.Body.AsSpan(55)));
                Assert.Equal(scale.Z, BinaryPrimitives.ReadSingleLittleEndian(update.Body.AsSpan(59)));
                grid.Simulator.Ack(107, update.Sequence);

                // The grid ignores a rotation that comes with a scale, so it goes by itself
                var turn = await grid.Simulator.ExpectAsync(MessageId.MultipleObjectUpdate, token);
                Assert.Equal(51, turn.Body.Length);
                Assert.Equal((byte)2, turn.Body[37]);
                Assert.Equal(rotation.X, BinaryPrimitives.ReadSingleLittleEndian(turn.Body.AsSpan(39)));
                Assert.Equal(rotation.Y, BinaryPrimitives.ReadSingleLittleEndian(turn.Body.AsSpan(43)));
                Assert.Equal(rotation.Z, BinaryPrimitives.ReadSingleLittleEndian(turn.Body.AsSpan(47)));
                var refresh = await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.Equal(44u, BinaryPrimitives.ReadUInt32LittleEndian(refresh.Body.AsSpan(34)));
                Assert.False(edit.IsCompleted);
                grid.Simulator.Send(MessageId.ObjectUpdate, 108, child);
                while (grid.Clock.HasOneShotTimer(TimeSpan.FromMilliseconds(200)) == false)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                grid.Clock.Advance(TimeSpan.FromMilliseconds(200));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 109, ObjectFull(44, childId, position, ObjectFlags.None, scale, rotation, parentLocalId: 43));
                var confirmed = await edit;
                Assert.Equal(43u, confirmed.ParentLocalId);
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
        public async Task LinkedPartUniformScaleSendsScaleThenSeparateRotationAndRequiresParentRetention()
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
                var childId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                var rootPosition = new Vector3(120, 130, 25);
                var original = new Vector3(1, 2, 0.5f);
                var child = ObjectFull(44, childId, original, ObjectFlags.None, parentLocalId: 43);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, rootPosition, ObjectFlags.None));
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, child);
                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == childId);
                var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 3);
                var scale = new Vector3(1.5f);
                var edit = client.Objects.SetPartTransformAsync(childId, new ObjectPartTransform(Rotation: rotation, Scale: scale) { UniformScale = true }, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 106, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root"));
                var scaled = await grid.Simulator.ExpectAsync(MessageId.MultipleObjectUpdate, token);
                Assert.Equal(51, scaled.Body.Length);
                Assert.Equal((byte)1, scaled.Body[32]);
                Assert.Equal(44u, BinaryPrimitives.ReadUInt32LittleEndian(scaled.Body.AsSpan(33)));
                Assert.Equal((byte)20, scaled.Body[37]);
                Assert.Equal((byte)12, scaled.Body[38]);
                Assert.Equal(scale.X, BinaryPrimitives.ReadSingleLittleEndian(scaled.Body.AsSpan(39)));
                Assert.Equal(scale.Y, BinaryPrimitives.ReadSingleLittleEndian(scaled.Body.AsSpan(43)));
                Assert.Equal(scale.Z, BinaryPrimitives.ReadSingleLittleEndian(scaled.Body.AsSpan(47)));
                grid.Simulator.Ack(107, scaled.Sequence);
                var rotated = await grid.Simulator.ExpectAsync(MessageId.MultipleObjectUpdate, token);
                Assert.Equal(51, rotated.Body.Length);
                Assert.Equal((byte)2, rotated.Body[37]);
                Assert.Equal((byte)12, rotated.Body[38]);
                Assert.Equal(rotation.X, BinaryPrimitives.ReadSingleLittleEndian(rotated.Body.AsSpan(39)));
                Assert.Equal(rotation.Y, BinaryPrimitives.ReadSingleLittleEndian(rotated.Body.AsSpan(43)));
                Assert.Equal(rotation.Z, BinaryPrimitives.ReadSingleLittleEndian(rotated.Body.AsSpan(47)));
                grid.Simulator.Ack(108, rotated.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 109, child);
                while (grid.Clock.HasOneShotTimer(TimeSpan.FromMilliseconds(200)) == false)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                grid.Clock.Advance(TimeSpan.FromMilliseconds(200));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 110, ObjectFull(44, childId, original, ObjectFlags.None, scale, rotation, parentLocalId: 43));
                var confirmed = await edit;
                Assert.Equal(43u, confirmed.ParentLocalId);
                Assert.Equal(original, confirmed.Position);
                Assert.Equal(scale, confirmed.Scale);
                Assert.True(MathF.Abs(Quaternion.Dot(rotation, confirmed.Rotation!.Value)) > 0.999999f);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("root")]
        [InlineData("parent")]
        [InlineData("owner")]
        [InlineData("modify")]
        public async Task LinkedPartTransformRejectsRootsUnobservedParentsAndUnmodifiableRoots(string outcome)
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
                var childId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                var rootPosition = new Vector3(120, 130, 25);
                var child = ObjectFull(44, childId, Vector3.UnitX, ObjectFlags.None, parentLocalId: outcome == "parent" ? 99u : 43u);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, rootPosition, ObjectFlags.None));
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, child);
                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == childId);
                var target = outcome == "root" ? s_objectId : childId;
                var edit = client.Objects.SetPartTransformAsync(target, new ObjectPartTransform(Position: Vector3.UnitY), token);
                if (outcome is "owner" or "modify")
                {
                    await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                    var owner = outcome == "owner" ? Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff") : GridFixture.Agent;
                    grid.Simulator.Send(MessageId.ObjectProperties, 106, ObjectPropertiesBody(s_objectId, owner, "Root", ownerMask: outcome == "modify" ? 0u : uint.MaxValue));
                }

                var error = await Assert.ThrowsAsync<ObjectException>(() => edit);
                var expected = outcome switch
                {
                    "root" => "PartTransformRequiresLinkedChild",
                    "parent" => "PartTransformParentNotObserved",
                    "owner" => "ObjectNotOwned",
                    _ => "ObjectNotModifiable",
                };
                Assert.Equal(expected, error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("empty-id")]
        [InlineData("no-fields")]
        [InlineData("uniform-without-scale")]
        [InlineData("nan")]
        [InlineData("huge-offset")]
        [InlineData("zero-rotation")]
        [InlineData("tiny-scale")]
        public async Task LinkedPartTransformRejectsInvalidInputBeforeConnecting(string invalid)
        {
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            Assert.ThrowsAny<ArgumentException>(() =>
            {
                switch (invalid)
                {
                    case "empty-id":
                        _ = client.Objects.SetPartTransformAsync(Guid.Empty, new ObjectPartTransform(Position: Vector3.Zero), TestContext.Current.CancellationToken);
                        break;
                    case "no-fields":
                        _ = client.Objects.SetPartTransformAsync(s_objectId, new ObjectPartTransform(), TestContext.Current.CancellationToken);
                        break;
                    case "uniform-without-scale":
                        _ = client.Objects.SetPartTransformAsync(s_objectId, new ObjectPartTransform(Rotation: Quaternion.Identity) { UniformScale = true }, TestContext.Current.CancellationToken);
                        break;
                    case "nan":
                        _ = client.Objects.SetPartTransformAsync(s_objectId, new ObjectPartTransform(Position: new Vector3(float.NaN, 0, 0)), TestContext.Current.CancellationToken);
                        break;
                    case "huge-offset":
                        _ = client.Objects.SetPartTransformAsync(s_objectId, new ObjectPartTransform(Position: new Vector3(5000, 0, 0)), TestContext.Current.CancellationToken);
                        break;
                    case "zero-rotation":
                        _ = client.Objects.SetPartTransformAsync(s_objectId, new ObjectPartTransform(Rotation: Quaternion.Zero), TestContext.Current.CancellationToken);
                        break;
                    default:
                        _ = client.Objects.SetPartTransformAsync(s_objectId, new ObjectPartTransform(Scale: new Vector3(0.001f)), TestContext.Current.CancellationToken);
                        break;
                }
            });
        }
    }
}
