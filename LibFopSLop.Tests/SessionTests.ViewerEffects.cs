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
        public async Task LookAtRowsPublishTheTargetAndConvertTargetlessPositions()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var effectId = Guid.NewGuid();
            var sourceId = Guid.NewGuid();
            var targetId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                using var subscribed = client.Subscribe<ViewerEffectReceivedEvent>();
                await using var reader = subscribed.ReadAllAsync(token).GetAsyncEnumerator(token);

                // A targetless LOOK_AT carries a global position (mouselook/freelook); receivers
                // convert it with the delivery circuit's region origin.
                var regionPosition = new Vector3(121f, 131.5f, 26.25f);
                var globalX = (double)(GridFixture.RegionHandle >> 32) + regionPosition.X;
                var globalY = (double)(GridFixture.RegionHandle & 0xFFFF_FFFF) + regionPosition.Y;
                var body = SimMessages.ViewerEffect(
                    GridFixture.Agent,
                    GridFixture.Session,
                    effectId,
                    SimMessages.ViewerEffectLookAt,
                    1000f,
                    Vector4.One,
                    SimMessages.LookAtEffectData(sourceId, Guid.Empty, globalX, globalY, regionPosition.Z, SimMessages.LookAtTargetMouselook));
                grid.Simulator.Send(MessageId.ViewerEffect, 105, body, PacketFlags.None);

                var received = await ExpectEventAsync<ViewerEffectReceivedEvent>(reader, item => item.Effect.EffectId == effectId);
                Assert.Equal(SimMessages.ViewerEffectLookAt, received.Effect.Type);
                Assert.Equal(sourceId, received.Effect.SourceId);
                Assert.Equal(Guid.Empty, received.Effect.TargetId);
                Assert.True(received.Effect.HasGlobalPosition);
                Assert.Equal(regionPosition.X, received.RegionPosition.X, 3);
                Assert.Equal(regionPosition.Y, received.RegionPosition.Y, 3);
                Assert.Equal(regionPosition.Z, received.RegionPosition.Z, 3);
                Assert.True(SimMessages.TryReadLookAtEffectData(
                    received.Effect.TypeData,
                    out _,
                    out _,
                    out _,
                    out _,
                    out _,
                    out var lookAtType));
                Assert.Equal(SimMessages.LookAtTargetMouselook, lookAtType);

                // An object-target row stores a local offset; the offset must not be converted as a
                // global position even when it is non-zero.
                var offsetEffectId = Guid.NewGuid();
                var offsetBody = SimMessages.ViewerEffect(
                    GridFixture.Agent,
                    GridFixture.Session,
                    offsetEffectId,
                    SimMessages.ViewerEffectLookAt,
                    1000f,
                    Vector4.One,
                    SimMessages.LookAtEffectData(sourceId, targetId, 0.5, -0.25, 1.5, SimMessages.LookAtTargetFocus));
                grid.Simulator.Send(MessageId.ViewerEffect, 105, offsetBody, PacketFlags.None);

                var offset = await ExpectEventAsync<ViewerEffectReceivedEvent>(reader, item => item.Effect.EffectId == offsetEffectId);
                Assert.Equal(sourceId, offset.Effect.SourceId);
                Assert.Equal(targetId, offset.Effect.TargetId);
                Assert.False(offset.Effect.HasGlobalPosition);
                Assert.True(SimMessages.TryReadLookAtEffectData(
                    offset.Effect.TypeData,
                    out _,
                    out var readTarget,
                    out var x,
                    out var y,
                    out var z,
                    out var type));
                Assert.Equal(targetId, readTarget);
                Assert.Equal(0.5, x);
                Assert.Equal(-0.25, y);
                Assert.Equal(1.5, z);
                Assert.Equal(SimMessages.LookAtTargetFocus, type);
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
        public async Task LookAtTimeoutsFreeTheSlotAndIdleOutranksConversation()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);

                // Hover (priority 4, 1 s timeout) blocks Idle (priority 1) while it lasts.
                var selfOffset = new Vector3(2f, 0f, 0f);
                Assert.True(client.Effects.TryLookAt(ViewerEffectLookAtTarget.Hover, GridFixture.Agent, selfOffset, out var hover, token));
                await hover;
                var hoverPacket = await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                Assert.True(SimMessages.TryReadViewerEffects(hoverPacket.Body, 8, out var hoverRows));
                Assert.Equal(1f, Assert.Single(hoverRows).Duration);
                Assert.False(client.Effects.TryLookAt(ViewerEffectLookAtTarget.Idle, GridFixture.Agent, selfOffset, out _, token));
                Assert.False(client.Effects.ExpireLookAt(out _, token));

                // After the timeout the effect clears with the NONE row (LLHUDEffectLookAt::update).
                await Task.Delay(1150, token);
                Assert.True(client.Effects.ExpireLookAt(out var expired, token));
                await expired;
                var clearPacket = await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                Assert.True(SimMessages.TryReadViewerEffects(clearPacket.Body, 8, out var clearRows));
                Assert.True(SimMessages.TryReadLookAtEffectData(Assert.Single(clearRows).TypeData, out _, out _, out _, out _, out _, out var clearType));
                Assert.Equal(SimMessages.LookAtTargetNone, clearType);
                Assert.Equal(ViewerEffectLookAtTarget.None, client.Effects.LookAtTarget);

                // Idle is accepted now, with its 3 s timeout, and outranks Conversation (priority 0).
                Assert.True(client.Effects.TryLookAt(ViewerEffectLookAtTarget.Idle, GridFixture.Agent, selfOffset, out var idle, token));
                await idle;
                var idlePacket = await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                Assert.True(SimMessages.TryReadViewerEffects(idlePacket.Body, 8, out var idleRows));
                Assert.Equal(3f, Assert.Single(idleRows).Duration);
                Assert.False(client.Effects.TryLookAt(ViewerEffectLookAtTarget.Conversation, Guid.NewGuid(), Vector3.Zero, out _, token));
                Assert.Equal(ViewerEffectLookAtTarget.Idle, client.Effects.LookAtTarget);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LookAtAndPointAtIssuedDuringARegionCrossingAreHeldAndSentOnEntry()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                using var transitions = client.Subscribe<RegionTransitionStartedEvent>();
                using var entered = client.Subscribe<RegionEnteredEvent>();
                await using var transitionReader = transitions.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var enteredReader = entered.ReadAllAsync(token).GetAsyncEnumerator(token);

                // A look-at sent before the crossing, so the clear below has something to clear.
                var selfOffset = new Vector3(2f, 0f, 0f);
                Assert.True(client.Effects.TryLookAt(ViewerEffectLookAtTarget.Idle, GridFixture.Agent, selfOffset, out var idle, token));
                await idle;
                await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                var lookAtId = client.Effects.LookAtEffectId;

                grid.Simulator.Send(MessageId.CrossedRegion, 105, CrossedRegionBody(GridFixture.Seed.AbsoluteUri, NeighborHandle, new Vector3(10, 20, 30)), PacketFlags.Reliable);
                await ExpectEventAsync<RegionTransitionStartedEvent>(transitionReader, item => item.Kind == "CrossedRegion");

                // Between the handoff and the new region's entry the session cannot carry a row. A viewer calls these
                // every frame, so they must not throw: the newest row of each effect is held.
                var target = Guid.NewGuid();
                var focusOffset = new Vector3(0.5f, -0.25f, 1.5f);
                Assert.True(client.Effects.TryLookAt(ViewerEffectLookAtTarget.Hover, target, Vector3.One, out var heldHover, token));
                Assert.True(heldHover.IsCompletedSuccessfully);
                Assert.True(client.Effects.TryLookAt(ViewerEffectLookAtTarget.Focus, target, focusOffset, out var heldFocus, token));
                Assert.True(heldFocus.IsCompletedSuccessfully);
                Assert.Equal(ViewerEffectLookAtTarget.Focus, client.Effects.LookAtTarget);
                Assert.False(client.Effects.ExpireLookAt(out _, token));
                Assert.True(client.Effects.PointAtAsync(target, focusOffset, ViewerEffectPointAtTarget.Select, token).IsCompletedSuccessfully);
                var pointAtId = client.Effects.PointAtEffectId;

                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                var reply = await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                grid.Neighbor.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent, NeighborHandle));
                grid.Neighbor.Ack(103, reply.Sequence);
                await ExpectEventAsync<RegionEnteredEvent>(enteredReader, item => item.RegionHandle == NeighborHandle);

                // Entry sends one row per held effect to the new simulator, under the same effect ids.
                var seenLookAt = false;
                var seenPointAt = false;
                while (seenLookAt == false || seenPointAt == false)
                {
                    var packet = await grid.Neighbor.ExpectAsync(MessageId.ViewerEffect, token);
                    Assert.True(SimMessages.TryReadViewerEffects(packet.Body, 8, out var rows));
                    var row = Assert.Single(rows);
                    if (row.Type == SimMessages.ViewerEffectLookAt)
                    {
                        Assert.False(seenLookAt);
                        seenLookAt = true;
                        Assert.Equal(lookAtId, row.EffectId);
                        Assert.True(SimMessages.TryReadLookAtEffectData(row.TypeData, out _, out var lookTarget, out var x, out var y, out var z, out var lookType));
                        Assert.Equal(target, lookTarget);
                        Assert.Equal(SimMessages.LookAtTargetFocus, lookType);
                        Assert.Equal(focusOffset.X, (float)x, 3);
                        Assert.Equal(focusOffset.Y, (float)y, 3);
                        Assert.Equal(focusOffset.Z, (float)z, 3);
                    }
                    else if (row.Type == SimMessages.ViewerEffectPointAt)
                    {
                        Assert.False(seenPointAt);
                        seenPointAt = true;
                        Assert.Equal(pointAtId, row.EffectId);
                    }
                }

                // Nothing is held any more: an unchanged target stays behind the 4 Hz gate.
                Assert.True(client.Effects.TryLookAt(ViewerEffectLookAtTarget.Focus, target, focusOffset, out var repeat, token));
                Assert.True(repeat.IsCompletedSuccessfully);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LookAtSendsGlobalTargetsKeepsTheIdAndHonorsPriority()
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

                var regionPosition = new Vector3(64.5f, 96.25f, 27f);
                await client.Effects.LookAtAsync(ViewerEffectLookAtTarget.Mouselook, Guid.Empty, regionPosition, token);
                var firstPacket = await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                Assert.True(SimMessages.TryReadViewerEffects(firstPacket.Body, 8, out var firstRows));
                var first = Assert.Single(firstRows);
                var effectId = first.EffectId;
                Assert.NotEqual(Guid.Empty, effectId);
                Assert.Equal(client.Effects.LookAtEffectId, effectId);
                Assert.Equal(SimMessages.ViewerEffectLookAt, first.Type);
                Assert.Equal(float.MaxValue / 2f, first.Duration);
                Assert.Equal(GridFixture.Agent, first.SourceId);
                Assert.Equal(Guid.Empty, first.TargetId);
                // The wire position is global; RegionPosition gains the region origin.
                var originX = (double)(GridFixture.RegionHandle >> 32);
                var originY = (double)(GridFixture.RegionHandle & 0xFFFF_FFFF);
                Assert.True(first.HasGlobalPosition);
                Assert.Equal(originX + regionPosition.X, first.GlobalX, 3);
                Assert.Equal(originY + regionPosition.Y, first.GlobalY, 3);
                Assert.Equal(regionPosition.Z, first.GlobalZ, 3);
                Assert.True(SimMessages.TryReadLookAtEffectData(
                    first.TypeData,
                    out var source,
                    out var target,
                    out _,
                    out _,
                    out _,
                    out var lookAtType));
                Assert.Equal(GridFixture.Agent, source);
                Assert.Equal(Guid.Empty, target);
                Assert.Equal(SimMessages.LookAtTargetMouselook, lookAtType);

                // A small move inside the 4 Hz window is throttled.
                await client.Effects.LookAtAsync(
                    ViewerEffectLookAtTarget.Mouselook,
                    Guid.Empty,
                    regionPosition + new Vector3(0.01f, 0f, 0f),
                    token);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ViewerEffect, TimeSpan.FromMilliseconds(200), token));

                // A lower-priority attention type never overrides mouselook.
                await client.Effects.LookAtAsync(
                    ViewerEffectLookAtTarget.Idle,
                    Guid.Empty,
                    regionPosition + new Vector3(1f, 0f, 0f),
                    token);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ViewerEffect, TimeSpan.FromMilliseconds(200), token));

                // Once the window passes, moving the gaze sends the same effect id.
                await Task.Delay(350, token);
                var movedPosition = regionPosition + new Vector3(0.5f, 0f, 0f);
                await client.Effects.LookAtAsync(ViewerEffectLookAtTarget.Mouselook, Guid.Empty, movedPosition, token);
                var movedPacket = await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                Assert.True(SimMessages.TryReadViewerEffects(movedPacket.Body, 8, out var movedRows));
                Assert.Equal(effectId, Assert.Single(movedRows).EffectId);

                // An object target packs a local offset, not a global position.
                await client.Effects.ClearLookAtAsync(token);
                await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                var objectId = Guid.NewGuid();
                await client.Effects.LookAtAsync(
                    ViewerEffectLookAtTarget.Select,
                    objectId,
                    new Vector3(0.25f, -0.5f, 1.5f),
                    token);
                var objectPacket = await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                Assert.True(SimMessages.TryReadViewerEffects(objectPacket.Body, 8, out var objectRows));
                var objectRow = Assert.Single(objectRows);
                Assert.Equal(objectId, objectRow.TargetId);
                Assert.False(objectRow.HasGlobalPosition);
                Assert.True(SimMessages.TryReadLookAtEffectData(
                    objectRow.TypeData,
                    out _,
                    out var readObject,
                    out var x,
                    out var y,
                    out var z,
                    out var objectType));
                Assert.Equal(objectId, readObject);
                Assert.Equal(0.25, x);
                Assert.Equal(-0.5, y);
                Assert.Equal(1.5, z);
                Assert.Equal(SimMessages.LookAtTargetSelect, objectType);

                // The clear row reuses the id with type NONE and zero duration, and clears once.
                await client.Effects.ClearLookAtAsync(token);
                var clearPacket = await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                Assert.True(SimMessages.TryReadViewerEffects(clearPacket.Body, 8, out var clearRows));
                var clear = Assert.Single(clearRows);
                Assert.Equal(effectId, clear.EffectId);
                Assert.Equal(SimMessages.ViewerEffectLookAt, clear.Type);
                Assert.Equal(0f, clear.Duration);
                Assert.True(SimMessages.TryReadLookAtEffectData(
                    clear.TypeData,
                    out _,
                    out var clearTarget,
                    out _,
                    out _,
                    out _,
                    out var clearType));
                Assert.Equal(Guid.Empty, clearTarget);
                Assert.Equal(SimMessages.LookAtTargetNone, clearType);
                await client.Effects.ClearLookAtAsync(token);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ViewerEffect, TimeSpan.FromMilliseconds(200), token));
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
