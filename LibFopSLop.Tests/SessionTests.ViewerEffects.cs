using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ViewerEffectRowsPublishResolvedSpiralGeometry()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var effectId = Guid.NewGuid();
            var sourceId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                using var subscribed = client.Subscribe<ViewerEffectReceivedEvent>();
                await using var reader = subscribed.ReadAllAsync(token).GetAsyncEnumerator(token);

                var regionPosition = new Vector3(120.5f, 130.25f, 25.5f);
                var globalX = (double)(GridFixture.RegionHandle >> 32) + regionPosition.X;
                var globalY = (double)(GridFixture.RegionHandle & 0xFFFF_FFFF) + regionPosition.Y;
                var typeData = SimMessages.SpiralEffectData(sourceId, Guid.Empty, globalX, globalY, regionPosition.Z);
                var body = SimMessages.ViewerEffect(
                    GridFixture.Agent,
                    GridFixture.Session,
                    effectId,
                    SimMessages.ViewerEffectPoint,
                    0.5f,
                    new Vector4(1f, 0.5f, 0.25f, 1f),
                    typeData);
                grid.Simulator.Send(MessageId.ViewerEffect, 105, body, PacketFlags.None);

                var received = await ExpectEventAsync<ViewerEffectReceivedEvent>(reader, item => item.Effect.EffectId == effectId);
                Assert.Equal(SimMessages.ViewerEffectPoint, received.Effect.Type);
                Assert.Equal(0.5f, received.Effect.Duration);
                Assert.Equal(sourceId, received.Effect.SourceId);
                Assert.Equal(Guid.Empty, received.Effect.TargetId);
                Assert.True(received.Effect.HasGlobalPosition);
                Assert.True(received.Effect.IsSpiralFamily);
                Assert.Equal(GridFixture.RegionHandle, received.RegionHandle);
                Assert.Equal(regionPosition.X, received.RegionPosition.X, 3);
                Assert.Equal(regionPosition.Y, received.RegionPosition.Y, 3);
                Assert.Equal(regionPosition.Z, received.RegionPosition.Z, 3);
                Assert.InRange(received.Effect.Color.Y, 0.49f, 0.51f);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SendViewerEffectPacksASpiralTypeDataBlock()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                // The startup login spiral is the first ViewerEffect row; consume it so the next one
                // is the point effect this test sends.
                await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                var globalPosition = new Vector3(128.5f, 129.25f, 25f);
                await client.Effects.SendPointAsync(globalPosition, 0.5f, new Vector4(1f, 0.5f, 0.25f, 1f), token);
                var packet = await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                Assert.True(SimMessages.TryReadViewerEffects(packet.Body, 8, out var effects));
                var effect = Assert.Single(effects);
                Assert.Equal(SimMessages.ViewerEffectPoint, effect.Type);
                Assert.Equal(0.5f, effect.Duration);
                Assert.Equal(Guid.Empty, effect.SourceId);
                Assert.Equal(Guid.Empty, effect.TargetId);
                Assert.True(effect.HasGlobalPosition);
                Assert.Equal(globalPosition.X, effect.GlobalX, 2);
                Assert.Equal(globalPosition.Y, effect.GlobalY, 2);
                Assert.Equal(globalPosition.Z, effect.GlobalZ, 2);
                Assert.Equal(SimMessages.SpiralEffectDataTypeSize, effect.TypeData.Length);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
        [Fact]
        public async Task PointAtKeepsOneEffectIdAcrossUpdatesAndClears()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                // The startup login spiral is the first ViewerEffect row; consume it.
                await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);

                var targetId = Guid.NewGuid();
                var firstOffset = new Vector3(0.25f, -0.5f, 1f);
                await client.Effects.PointAtAsync(targetId, firstOffset, ViewerEffectPointAtTarget.Select, token);
                var firstPacket = await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                Assert.True(SimMessages.TryReadViewerEffects(firstPacket.Body, 8, out var firstRows));
                var first = Assert.Single(firstRows);
                var effectId = first.EffectId;
                Assert.NotEqual(Guid.Empty, effectId);
                Assert.Equal(client.Effects.PointAtEffectId, effectId);
                Assert.Equal(SimMessages.ViewerEffectPointAt, first.Type);
                Assert.Equal(float.MaxValue / 4f, first.Duration);
                Assert.True(SimMessages.TryReadPointAtEffectData(
                    first.TypeData,
                    out var firstSource,
                    out var firstTarget,
                    out var firstX,
                    out var firstY,
                    out var firstZ,
                    out var firstType));
                Assert.Equal(GridFixture.Agent, firstSource);
                Assert.Equal(targetId, firstTarget);
                Assert.Equal(firstOffset.X, firstX, 4);
                Assert.Equal(firstOffset.Y, firstY, 4);
                Assert.Equal(firstOffset.Z, firstZ, 4);
                Assert.Equal(SimMessages.PointAtTargetSelect, firstType);

                // Moving >5 cm inside the 4 Hz window is throttled.
                var secondOffset = firstOffset + new Vector3(0.5f, 0f, 0f);
                await client.Effects.PointAtAsync(targetId, secondOffset, ViewerEffectPointAtTarget.Select, token);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ViewerEffect, TimeSpan.FromMilliseconds(200), token));

                // Once the window passes, the new offset is sent with the same effect id.
                await Task.Delay(350, token);
                await client.Effects.PointAtAsync(targetId, secondOffset, ViewerEffectPointAtTarget.Select, token);
                var movedPacket = await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                Assert.True(SimMessages.TryReadViewerEffects(movedPacket.Body, 8, out var movedRows));
                var moved = Assert.Single(movedRows);
                Assert.Equal(effectId, moved.EffectId);
                Assert.True(SimMessages.TryReadPointAtEffectData(
                    moved.TypeData,
                    out _,
                    out var movedTarget,
                    out var movedX,
                    out _,
                    out _,
                    out var movedType));
                Assert.Equal(targetId, movedTarget);
                Assert.Equal(secondOffset.X, movedX, 4);
                Assert.Equal(SimMessages.PointAtTargetSelect, movedType);

                // A new target sends immediately (priority change) and keeps the same id.
                var grabTarget = Guid.NewGuid();
                await client.Effects.PointAtAsync(grabTarget, new Vector3(2f, 0f, 0f), ViewerEffectPointAtTarget.Grab, token);
                var grabPacket = await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                Assert.True(SimMessages.TryReadViewerEffects(grabPacket.Body, 8, out var grabRows));
                var grab = Assert.Single(grabRows);
                Assert.Equal(effectId, grab.EffectId);
                Assert.True(SimMessages.TryReadPointAtEffectData(
                    grab.TypeData,
                    out _,
                    out var grabTargetId,
                    out _,
                    out _,
                    out _,
                    out var grabType));
                Assert.Equal(grabTarget, grabTargetId);
                Assert.Equal(SimMessages.PointAtTargetGrab, grabType);

                // The clear row reuses the id with type NONE, a null target, zero position and duration.
                await client.Effects.ClearPointAtAsync(token);
                var clearPacket = await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                Assert.True(SimMessages.TryReadViewerEffects(clearPacket.Body, 8, out var clearRows));
                var clear = Assert.Single(clearRows);
                Assert.Equal(effectId, clear.EffectId);
                Assert.Equal(SimMessages.ViewerEffectPointAt, clear.Type);
                Assert.Equal(0f, clear.Duration);
                Assert.True(SimMessages.TryReadPointAtEffectData(
                    clear.TypeData,
                    out var clearSource,
                    out var clearTarget,
                    out var clearX,
                    out var clearY,
                    out var clearZ,
                    out var clearType));
                Assert.Equal(GridFixture.Agent, clearSource);
                Assert.Equal(Guid.Empty, clearTarget);
                Assert.Equal(0.0, clearX);
                Assert.Equal(0.0, clearY);
                Assert.Equal(0.0, clearZ);
                Assert.Equal(SimMessages.PointAtTargetNone, clearType);

                // Clearing twice is a no-op, and a later selection reuses the stable id.
                await client.Effects.ClearPointAtAsync(token);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ViewerEffect, TimeSpan.FromMilliseconds(200), token));
                await client.Effects.PointAtAsync(grabTarget, Vector3.Zero, ViewerEffectPointAtTarget.Select, token);
                var reselectPacket = await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                Assert.True(SimMessages.TryReadViewerEffects(reselectPacket.Body, 8, out var reselectRows));
                Assert.Equal(effectId, Assert.Single(reselectRows).EffectId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SendResetSkeletonPacksTheTargetAndAnimationFlag()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                // The startup login spiral is the first ViewerEffect row; consume it.
                await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);

                var targetId = Guid.NewGuid();
                await client.Effects.SendResetSkeletonAsync(targetId, resetAnimations: true, token);
                var packet = await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                Assert.True(SimMessages.TryReadViewerEffects(packet.Body, 8, out var rows));
                var effect = Assert.Single(rows);
                Assert.Equal(SimMessages.ViewerEffectResetSkeleton, effect.Type);
                Assert.Equal(1f, effect.Duration);
                Assert.Equal(GridFixture.Agent, effect.AgentId);
                Assert.True(SimMessages.TryReadResetSkeletonEffectData(
                    effect.TypeData,
                    out var readTarget,
                    out var resetAnimations));
                Assert.Equal(targetId, readTarget);
                Assert.True(resetAnimations);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
