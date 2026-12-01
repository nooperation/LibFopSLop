using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ShapeParametersUseViewerVolumeQuantaAndRequireMatchingFullStateReadback()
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
                var original = new ObjectShapeParameters();
                var custom = original with { ProfileHollow = 2500, PathTwist = 30, PathScaleX = 120, ProfileBegin = 1000, ProfileEnd = 49000 };
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, ObjectFlags.None, shapeBytes: ShapeBytes(original)));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var edit = client.Objects.SetShapeParametersAsync(s_objectId, custom, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, position, ObjectFlags.None, shapeBytes: ShapeBytes(original)));
                var packet = await grid.Simulator.ExpectAsync(MessageId.ObjectShape, token);
                Assert.True((packet.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(60, packet.Body.Length);
                Assert.Equal((byte)1, packet.Body[32]);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(33)));
                Assert.Equal(custom.PathCurve, packet.Body[37]);
                Assert.Equal(custom.ProfileCurve, packet.Body[38]);
                Assert.Equal(custom.PathBegin, BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(39)));
                Assert.Equal(custom.PathEnd, BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(41)));
                Assert.Equal(custom.PathScaleX, packet.Body[43]);
                Assert.Equal(custom.PathScaleY, packet.Body[44]);
                Assert.Equal(custom.PathShearX, packet.Body[45]);
                Assert.Equal(custom.PathShearY, packet.Body[46]);
                Assert.Equal(unchecked((byte)custom.PathTwist), packet.Body[47]);
                Assert.Equal(unchecked((byte)custom.PathTwistBegin), packet.Body[48]);
                Assert.Equal(unchecked((byte)custom.PathRadiusOffset), packet.Body[49]);
                Assert.Equal(unchecked((byte)custom.PathTaperX), packet.Body[50]);
                Assert.Equal(unchecked((byte)custom.PathTaperY), packet.Body[51]);
                Assert.Equal(custom.PathRevolutions, packet.Body[52]);
                Assert.Equal(unchecked((byte)custom.PathSkew), packet.Body[53]);
                Assert.Equal(custom.ProfileBegin, BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(54)));
                Assert.Equal(custom.ProfileEnd, BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(56)));
                Assert.Equal(custom.ProfileHollow, BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(58)));
                grid.Simulator.Ack(107, packet.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.False(edit.IsCompleted);
                grid.Simulator.Send(MessageId.ObjectUpdate, 108, ObjectFull(43, s_objectId, position, ObjectFlags.None, shapeBytes: ShapeBytes(original)));
                while (grid.Clock.HasOneShotTimer(TimeSpan.FromMilliseconds(200)) == false)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                grid.Clock.Advance(TimeSpan.FromMilliseconds(200));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 109, ObjectFull(43, s_objectId, position, ObjectFlags.None, shapeBytes: ShapeBytes(custom)));
                var confirmed = await edit;
                Assert.Equal(custom, confirmed.Shape);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ShapeParametersTimeOutWithoutMatchingReadback()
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
                var original = new ObjectShapeParameters();
                var custom = original with { PathTaperX = -25 };
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, ObjectFlags.None, shapeBytes: ShapeBytes(original)));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var edit = client.Objects.SetShapeParametersAsync(s_objectId, custom, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, position, ObjectFlags.None, shapeBytes: ShapeBytes(original)));
                await grid.Simulator.ExpectAsync(MessageId.ObjectShape, token);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, ObjectFull(43, s_objectId, position, ObjectFlags.None, shapeBytes: ShapeBytes(original)));
                while (grid.Clock.HasOneShotTimer(TimeSpan.FromMilliseconds(200)) == false)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                grid.Clock.Advance(TimeSpan.FromSeconds(20));
                Assert.Equal("ObjectShapeParametersReadbackTimeout", (await Assert.ThrowsAsync<ObjectException>(() => edit)).Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ShapeParametersRejectChildrenBeforeSending()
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
                var childId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, ObjectFlags.None));
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(44, childId, Vector3.UnitX, ObjectFlags.None, parentLocalId: 43));
                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == childId);
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var edit = client.Objects.SetShapeParametersAsync(childId, new ObjectShapeParameters(), cancellation.Token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 106, ObjectPropertiesBody(childId, GridFixture.Agent, "Child"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, ObjectFull(44, childId, Vector3.UnitX, ObjectFlags.None, parentLocalId: 43));
                var shape = await grid.Simulator.ExpectAsync(MessageId.ObjectShape, token);
                Assert.Equal(44u, BinaryPrimitives.ReadUInt32LittleEndian(shape.Body.AsSpan(33)));
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => edit);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("empty-id")]
        [InlineData("null")]
        public async Task ShapeParametersRejectInvalidInputBeforeConnecting(string invalid)
        {
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            Assert.ThrowsAny<ArgumentException>(() =>
            {
                _ = client.Objects.SetShapeParametersAsync(
                    invalid == "empty-id" ? Guid.Empty : s_objectId,
                    invalid == "null" ? null! : new ObjectShapeParameters(),
                    TestContext.Current.CancellationToken);
            });
        }

        private static byte[] ShapeBytes(ObjectShapeParameters shape)
        {
            var bytes = new byte[23];
            bytes[0] = shape.PathCurve;
            bytes[1] = shape.ProfileCurve;
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), shape.PathBegin);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), shape.PathEnd);
            bytes[6] = shape.PathScaleX;
            bytes[7] = shape.PathScaleY;
            bytes[8] = shape.PathShearX;
            bytes[9] = shape.PathShearY;
            bytes[10] = unchecked((byte)shape.PathTwist);
            bytes[11] = unchecked((byte)shape.PathTwistBegin);
            bytes[12] = unchecked((byte)shape.PathRadiusOffset);
            bytes[13] = unchecked((byte)shape.PathTaperX);
            bytes[14] = unchecked((byte)shape.PathTaperY);
            bytes[15] = shape.PathRevolutions;
            bytes[16] = unchecked((byte)shape.PathSkew);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(17), shape.ProfileBegin);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(19), shape.ProfileEnd);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(21), shape.ProfileHollow);
            return bytes;
        }
    }
}
