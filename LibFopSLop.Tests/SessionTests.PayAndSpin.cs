using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task PayPriceReadsTheButtonsAndPublishesUnsolicitedReplies()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<ObjectPayPriceEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var priceTask = client.Objects.GetPayPriceAsync(s_objectId, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.RequestPayPrice, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(16, request.Body.Length);
                Assert.Equal(s_objectId, new Guid(request.Body, bigEndian: true));

                grid.Simulator.Send(MessageId.PayPriceReply, 105, PayPriceBody(s_objectId, 10, [1, 5, 20]));
                var price = await priceTask;
                Assert.Equal(s_objectId, price.ObjectId);
                Assert.Equal(10, price.DefaultPayPrice);
                Assert.Equal(new[] { 1, 5, 20 }, price.PayButtons);

                grid.Simulator.Send(MessageId.PayPriceReply, 106, PayPriceBody(s_objectId, -1, []));
                var observed = await ExpectEventAsync<ObjectPayPriceEvent>(reader, item => item.Price.ObjectId == s_objectId);
                Assert.Equal(-1, observed.Price.DefaultPayPrice);
                Assert.Empty(observed.Price.PayButtons);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SpinSendsTheViewerBodies()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var started = client.Subscribe<ObjectSpinStartedEvent>();
                using var stopped = client.Subscribe<ObjectSpinStoppedEvent>();
                await using var startedReader = started.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var stoppedReader = stopped.ReadAllAsync(token).GetAsyncEnumerator(token);

                await client.Objects.StartSpinAsync(s_objectId, token);
                var start = await grid.Simulator.ExpectAsync(MessageId.ObjectSpinStart, token);
                Assert.Equal(48, start.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(start.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(start.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(s_objectId, new Guid(start.Body.AsSpan(32, 16), bigEndian: true));
                Assert.True(await startedReader.MoveNextAsync());
                Assert.Equal(s_objectId, startedReader.Current.ObjectId);

                var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
                await client.Objects.SpinToAsync(s_objectId, yaw, token);
                var update = await grid.Simulator.ExpectAsync(MessageId.ObjectSpinUpdate, token);
                Assert.Equal(60, update.Body.Length);
                Assert.Equal(s_objectId, new Guid(update.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(0f, BitConverter.ToSingle(update.Body, 48), 4);
                Assert.Equal(0f, BitConverter.ToSingle(update.Body, 52), 4);
                Assert.Equal(0.7071f, BitConverter.ToSingle(update.Body, 56), 3);

                await client.Objects.StopSpinAsync(s_objectId, token);
                var stop = await grid.Simulator.ExpectAsync(MessageId.ObjectSpinStop, token);
                Assert.Equal(48, stop.Body.Length);
                Assert.True(await stoppedReader.MoveNextAsync());
                Assert.Equal(s_objectId, stoppedReader.Current.ObjectId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SpinDeltasComposeOntoTheCapturedRootRotation()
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
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(10, 20, 25), ObjectFlags.CanModify));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId);

                await client.Objects.StartSpinAsync(s_objectId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSpinStart, token);
                var first = await client.Objects.SpinByAsync(s_objectId, MathF.PI / 2, 0, Vector3.UnitX, token);
                var yawUpdate = await grid.Simulator.ExpectAsync(MessageId.ObjectSpinUpdate, token);
                Assert.Equal(0.7071f, BitConverter.ToSingle(yawUpdate.Body, 56), 3);
                Assert.Equal(0.7071f, first.W, 3);

                var second = await client.Objects.SpinByAsync(s_objectId, 0, MathF.PI / 2, Vector3.UnitX, token);
                var pitchUpdate = await grid.Simulator.ExpectAsync(MessageId.ObjectSpinUpdate, token);
                Assert.Equal(0.5f, BitConverter.ToSingle(pitchUpdate.Body, 48), 3);
                // Viewer order is world-axis pitch after yaw, which is Hamilton pitch*yaw; the y term is negative.
                Assert.Equal(-0.5f, BitConverter.ToSingle(pitchUpdate.Body, 52), 3);
                Assert.Equal(0.5f, BitConverter.ToSingle(pitchUpdate.Body, 56), 3);
                Assert.Equal(0.5f, second.W, 3);

                await client.Objects.StopSpinAsync(s_objectId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSpinStop, token);
                await Assert.ThrowsAsync<ObjectException>(() => client.Objects.SpinByAsync(s_objectId, 0.1f, 0, Vector3.UnitX, token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task CameraFollowPropertiesAndConstraintAreTracked()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var properties = client.Subscribe<CameraFollowPropertiesEvent>();
                using var cleared = client.Subscribe<CameraFollowClearedEvent>();
                using var active = client.Subscribe<CameraFollowActiveEvent>();
                using var constraint = client.Subscribe<CameraConstraintEvent>();
                await using var propertiesReader = properties.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var clearedReader = cleared.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var activeReader = active.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var constraintReader = constraint.ReadAllAsync(token).GetAsyncEnumerator(token);

                grid.Simulator.Send(MessageId.SetFollowCamProperties, 105, FollowCamBody(s_objectId, (12, 1f), (7, 3.5f)), PacketFlags.Reliable);
                var update = await ExpectEventAsync<CameraFollowPropertiesEvent>(propertiesReader, item => item.SourceId == s_objectId);
                Assert.Equal(2, update.Properties.Count);
                Assert.Equal(12, update.Properties[0].Type);
                Assert.Equal(7, update.Properties[1].Type);
                Assert.Equal(3.5f, update.Properties[1].Value);
                Assert.Equal(12, CameraPropertyType.Active);
                Assert.Equal(7, CameraPropertyType.Distance);
                Assert.Equal(8, CameraPropertyType.BehindnessAngle);
                Assert.Equal(17, CameraPropertyType.Focus);
                Assert.Equal(1, CameraPropertyType.FocusOffset);
                Assert.Single(client.Camera.FollowedObjects);
                Assert.Equal(s_objectId, client.Camera.ActiveSource);
                var activeUpdate = await ExpectEventAsync<CameraFollowActiveEvent>(activeReader, item => item.SourceId == s_objectId);
                Assert.Equal(s_objectId, activeUpdate.SourceId);

                // Partial updates merge into the source's existing rows; a touched vector gets zero components.
                grid.Simulator.Send(MessageId.SetFollowCamProperties, 106, FollowCamBody(s_objectId, (7, 4.5f), (14, 1f), (15, 2f)), PacketFlags.Reliable);
                var merged = await ExpectEventAsync<CameraFollowPropertiesEvent>(propertiesReader, item => item.SourceId == s_objectId);
                Assert.Equal(5, merged.Properties.Count);
                Assert.Equal(12, merged.Properties[0].Type);
                Assert.Equal(4.5f, merged.Properties[1].Value);
                Assert.Equal(1f, merged.Properties[2].Value);
                Assert.Equal(2f, merged.Properties[3].Value);
                Assert.Equal(CameraPropertyType.PositionZ, merged.Properties[4].Type);
                Assert.Equal(0f, merged.Properties[4].Value);

                // The viewer rebuilds the whole vector per message: a later X-only row zeroes the earlier Y.
                grid.Simulator.Send(MessageId.SetFollowCamProperties, 110, FollowCamBody(s_objectId, (14, 5f)), PacketFlags.Reliable);
                var rebuilt = await ExpectEventAsync<CameraFollowPropertiesEvent>(propertiesReader, item => item.SourceId == s_objectId);
                Assert.Equal(5f, rebuilt.Properties.Single(row => row.Type == CameraPropertyType.PositionX).Value);
                Assert.Equal(0f, rebuilt.Properties.Single(row => row.Type == CameraPropertyType.PositionY).Value);
                Assert.Equal(0f, rebuilt.Properties.Single(row => row.Type == CameraPropertyType.PositionZ).Value);

                grid.Simulator.Send(MessageId.CameraConstraint, 107, ConstraintBody(new Vector4(0, 1, 0, 2.5f)), PacketFlags.None);
                var plane = await ExpectEventAsync<CameraConstraintEvent>(constraintReader, item => item.Plane.W == 2.5f);
                Assert.Equal(new Vector4(0, 1, 0, 2.5f), plane.Plane);
                Assert.Equal(new Vector4(0, 1, 0, 2.5f), client.Camera.ConstraintPlane!.Value);

                grid.Simulator.Send(MessageId.SetFollowCamProperties, 108, FollowCamBody(s_objectId, (12, 0f)), PacketFlags.Reliable);
                var inactive = await ExpectEventAsync<CameraFollowActiveEvent>(activeReader, item => item.SourceId is null);
                Assert.Null(inactive.SourceId);
                Assert.Null(client.Camera.ActiveSource);

                grid.Simulator.Send(MessageId.ClearFollowCamProperties, 109, s_objectId.ToByteArray(bigEndian: true), PacketFlags.Reliable);
                var clear = await ExpectEventAsync<CameraFollowClearedEvent>(clearedReader, item => item.SourceId == s_objectId);
                Assert.Equal(s_objectId, clear.SourceId);
                Assert.Empty(client.Camera.FollowedObjects);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] PayPriceBody(Guid objectId, int defaultPrice, int[] buttons)
        {
            var body = new byte[16 + 4 + 1 + buttons.Length * 4];
            objectId.ToByteArray(bigEndian: true).CopyTo(body, 0);
            BitConverter.TryWriteBytes(body.AsSpan(16), defaultPrice);
            body[20] = checked((byte)buttons.Length);
            for (var index = 0; index < buttons.Length; index++)
            {
                BitConverter.TryWriteBytes(body.AsSpan(21 + index * 4), buttons[index]);
            }

            return body;
        }

        private static byte[] FollowCamBody(Guid objectId, params (int Type, float Value)[] properties)
        {
            var body = new byte[16 + 1 + properties.Length * 8];
            objectId.ToByteArray(bigEndian: true).CopyTo(body, 0);
            body[16] = checked((byte)properties.Length);
            for (var index = 0; index < properties.Length; index++)
            {
                BitConverter.TryWriteBytes(body.AsSpan(17 + index * 8), properties[index].Type);
                BitConverter.TryWriteBytes(body.AsSpan(21 + index * 8), properties[index].Value);
            }

            return body;
        }

        private static byte[] ConstraintBody(Vector4 plane)
        {
            var body = new byte[16];
            BitConverter.TryWriteBytes(body.AsSpan(0), plane.X);
            BitConverter.TryWriteBytes(body.AsSpan(4), plane.Y);
            BitConverter.TryWriteBytes(body.AsSpan(8), plane.Z);
            BitConverter.TryWriteBytes(body.AsSpan(12), plane.W);
            return body;
        }
    }
}
