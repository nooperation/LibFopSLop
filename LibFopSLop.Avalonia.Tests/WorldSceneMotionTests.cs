using System.Diagnostics;
using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldSceneMotionTests
{
    [Fact]
    public void MovingRootAdvancesByItsVelocityWithoutBumpingTheSceneRevision()
    {
        var scene = new WorldScene();
        var now = Stopwatch.GetTimestamp();
        var id = Guid.NewGuid();
        AddMovingObject(scene, id, velocity: Vector3.UnitX, motionTimestamp: now);
        var revision = scene.Revision;

        scene.AdvanceMovingObjectMotion(0.05f, nowTimestamp: now + Ticks(0.05));

        Assert.True(scene.TryGetObject(id, out var moved));
        Assert.NotNull(moved);
        Assert.Equal(10.05f, moved!.Position.X, 3);
        Assert.Equal(revision, scene.Revision);
    }

    [Fact]
    public void AccelerationIsIntegratedWithThePhysicsTimestepCorrection()
    {
        var scene = new WorldScene();
        var now = Stopwatch.GetTimestamp();
        var id = Guid.NewGuid();
        AddMovingObject(
            scene,
            id,
            velocity: Vector3.Zero,
            acceleration: Vector3.UnitX,
            motionTimestamp: now);

        scene.AdvanceMovingObjectMotion(0.1f, nowTimestamp: now + Ticks(0.1));

        Assert.True(scene.TryGetObject(id, out var moved));
        // (0 + 0.5 * (0.1 - 1/45) * 1) * 0.1
        var expected = 0.5f * (0.1f - (1f / 45f)) * 0.1f;
        Assert.Equal(10f + expected, moved!.Position.X, 4);
        Assert.Equal(0.1f, moved.Velocity.X, 3);
    }

    [Fact]
    public void AngularVelocityRotatesTheRoot()
    {
        var scene = new WorldScene();
        var now = Stopwatch.GetTimestamp();
        var id = Guid.NewGuid();
        AddMovingObject(
            scene,
            id,
            velocity: Vector3.Zero,
            angularVelocity: Vector3.UnitZ,
            motionTimestamp: now);

        scene.AdvanceMovingObjectMotion(0.1f, nowTimestamp: now + Ticks(0.1));

        Assert.True(scene.TryGetObject(id, out var moved));
        var angle = 2f * MathF.Acos(Math.Clamp(MathF.Abs(moved!.Rotation.W), 0f, 1f));
        Assert.Equal(0.1f, angle, 3);
    }

    [Fact]
    public void AHeldSpinLeavesTheObjectAsItIsButLetsItTravel()
    {
        var scene = new WorldScene();
        var now = Stopwatch.GetTimestamp();
        var id = Guid.NewGuid();
        AddMovingObject(scene, id, velocity: Vector3.UnitX, angularVelocity: Vector3.UnitZ, motionTimestamp: now);
        Assert.True(scene.TryGetObject(id, out var before));

        scene.AdvanceMovingObjectMotion(0.05f, nowTimestamp: now + Ticks(0.05), holdSpin: true);

        Assert.True(scene.TryGetObject(id, out var moved));
        Assert.Equal(before!.Rotation, moved!.Rotation);
        Assert.Equal(10.05f, moved.Position.X, 3);
    }

    [Fact]
    public void ParentedPrimsAndAttachmentsStillApplyAngularVelocityLocally()
    {
        var scene = new WorldScene();
        var now = Stopwatch.GetTimestamp();
        var child = Guid.NewGuid();
        var attachment = Guid.NewGuid();
        AddMovingObject(
            scene,
            child,
            velocity: Vector3.Zero,
            angularVelocity: Vector3.UnitZ,
            motionTimestamp: now,
            parentLocalId: 1);
        AddMovingObject(
            scene,
            attachment,
            velocity: Vector3.Zero,
            angularVelocity: Vector3.UnitZ,
            motionTimestamp: now,
            attachmentPoint: 34);
        Assert.True(scene.TryGetObject(child, out var childBefore));
        Assert.True(scene.TryGetObject(attachment, out var attachmentBefore));

        scene.AdvanceMovingObjectMotion(0.1f, nowTimestamp: now + Ticks(0.1));

        Assert.True(scene.TryGetObject(child, out var childAfter));
        Assert.True(scene.TryGetObject(attachment, out var attachmentAfter));
        // Positions stay linkset-local; only rotation is interpolated.
        Assert.Equal(childBefore!.Position, childAfter!.Position);
        Assert.Equal(attachmentBefore!.Position, attachmentAfter!.Position);
        Assert.NotEqual(childBefore.Rotation, childAfter.Rotation);
        Assert.NotEqual(attachmentBefore.Rotation, attachmentAfter.Rotation);
    }

    [Fact]
    public void AngularVelocityKeepsSpinningAfterLinearPredictionStops()
    {
        var scene = new WorldScene();
        var now = Stopwatch.GetTimestamp();
        var id = Guid.NewGuid();
        AddMovingObject(
            scene,
            id,
            velocity: Vector3.UnitX,
            angularVelocity: Vector3.UnitZ,
            motionTimestamp: now - Ticks(3.5));

        scene.AdvanceMovingObjectMotion(0.1f, nowTimestamp: now);

        Assert.True(scene.TryGetObject(id, out var moved));
        // Linear prediction stopped after 3 s, but llTargetOmega keeps spinning.
        Assert.Equal(10f, moved!.Position.X, 4);
        var angle = 2f * MathF.Acos(Math.Clamp(MathF.Abs(moved.Rotation.W), 0f, 1f));
        Assert.Equal(0.1f, angle, 3);
    }

    [Fact]
    public void SelectedRootsAreNotDeadReckoned()
    {
        var scene = new WorldScene();
        var now = Stopwatch.GetTimestamp();
        var id = Guid.NewGuid();
        AddMovingObject(scene, id, velocity: Vector3.UnitX, motionTimestamp: now);

        scene.AdvanceMovingObjectMotion(
            0.1f,
            isSelected: candidate => candidate == id,
            nowTimestamp: now + Ticks(0.1));

        Assert.True(scene.TryGetObject(id, out var unchanged));
        Assert.Equal(10f, unchanged!.Position.X, 4);
    }

    [Fact]
    public void ParentedAndAttachmentRootsAreNotDeadReckoned()
    {
        var scene = new WorldScene();
        var now = Stopwatch.GetTimestamp();
        var parent = Guid.NewGuid();
        var child = Guid.NewGuid();
        var attachment = Guid.NewGuid();
        AddMovingObject(scene, parent, velocity: Vector3.Zero, motionTimestamp: now);
        AddMovingObject(scene, child, velocity: Vector3.UnitX, motionTimestamp: now, parentLocalId: 1);
        AddMovingObject(scene, attachment, velocity: Vector3.UnitX, motionTimestamp: now, attachmentPoint: 34);

        scene.AdvanceMovingObjectMotion(0.1f, nowTimestamp: now + Ticks(0.1));

        Assert.True(scene.TryGetObject(child, out var childObject));
        Assert.True(scene.TryGetObject(attachment, out var attachmentObject));
        Assert.Equal(10f, childObject!.Position.X, 4);
        Assert.Equal(10f, attachmentObject!.Position.X, 4);
    }

    [Fact]
    public void PredictionPhasesOutBetweenTwoAndThreeSecondsAndStopsAfterThree()
    {
        var scene = new WorldScene();
        var now = Stopwatch.GetTimestamp();
        var phased = Guid.NewGuid();
        var expired = Guid.NewGuid();
        AddMovingObject(scene, phased, velocity: Vector3.UnitX, motionTimestamp: now - Ticks(2.5));
        AddMovingObject(scene, expired, velocity: Vector3.UnitX, motionTimestamp: now - Ticks(3.5));

        scene.AdvanceMovingObjectMotion(0.1f, nowTimestamp: now);

        Assert.True(scene.TryGetObject(phased, out var phasedObject));
        Assert.True(scene.TryGetObject(expired, out var expiredObject));
        // Half phase: step = 0.05 s at 1 m/s.
        Assert.Equal(10.05f, phasedObject!.Position.X, 3);
        Assert.Equal(10f, expiredObject!.Position.X, 4);
    }

    [Fact]
    public void SnapshotsSeeInterpolatedPositionsWithoutARevisionBump()
    {
        var scene = new WorldScene();
        var now = Stopwatch.GetTimestamp();
        var id = Guid.NewGuid();
        AddMovingObject(scene, id, velocity: Vector3.UnitX, motionTimestamp: now);
        var before = scene.Capture(includeAttachmentState: false);
        Assert.Equal(10f, before.Objects.Single(item => item.Id == id).Position.X, 4);

        scene.AdvanceMovingObjectMotion(0.05f, nowTimestamp: now + Ticks(0.05));

        var after = scene.Capture(includeAttachmentState: false);
        Assert.Equal(10.05f, after.Objects.Single(item => item.Id == id).Position.X, 3);
    }

    [Fact]
    public void DynamicBuildsReuseTheBasisWhenOnlyMotionAdvancedButFullCapturesStayLive()
    {
        var scene = new WorldScene();
        var now = Stopwatch.GetTimestamp();
        var id = Guid.NewGuid();
        AddMovingObject(scene, id, velocity: Vector3.UnitX, motionTimestamp: now);
        var first = scene.CaptureDynamicBuild();

        scene.AdvanceMovingObjectMotion(0.05f, nowTimestamp: now + Ticks(0.05));

        // Motion alone: the dynamic build shares the previous object array (no whole-scene copy/index rebuild).
        var reused = scene.CaptureDynamicBuild();
        Assert.Same(first.Objects, reused.Objects);
        Assert.Equal(1, scene.DynamicBasisReuses);

        // Diagnostics/picking captures still see the interpolated pose.
        var live = scene.Capture(includeAttachmentState: false);
        Assert.Equal(10.05f, live.Objects.Single(item => item.Id == id).Position.X, 3);

        // A real object change is never hidden by the motion tolerance.
        var otherId = Guid.NewGuid();
        AddMovingObject(scene, otherId, velocity: Vector3.Zero, motionTimestamp: now);
        var afterAdd = scene.CaptureDynamicBuild();
        Assert.Contains(afterAdd.Objects, item => item.Id == otherId);
    }

    [Fact]
    public void AvatarOverlayCapturesReuseTheBasisOnlyWhenNoAttachmentMoved()
    {
        var scene = new WorldScene();
        var now = Stopwatch.GetTimestamp();
        AddMovingObject(scene, Guid.NewGuid(), velocity: Vector3.UnitX, motionTimestamp: now);
        var first = scene.CaptureAvatarOverlay();

        scene.AdvanceMovingObjectMotion(0.05f, nowTimestamp: now + Ticks(0.05));
        Assert.Same(first.Objects, scene.CaptureAvatarOverlay().Objects);
        Assert.Equal(1, scene.OverlayBasisReuses);

        // A spinning worn attachment is baked by the overlay, so its motion must produce a fresh basis.
        var attachmentId = Guid.NewGuid();
        AddMovingObject(
            scene,
            attachmentId,
            velocity: Vector3.Zero,
            angularVelocity: Vector3.UnitZ,
            motionTimestamp: now,
            attachmentPoint: 2);
        var withAttachment = scene.CaptureAvatarOverlay();
        scene.AdvanceMovingObjectMotion(0.05f, nowTimestamp: now + Ticks(0.1));
        var afterSpin = scene.CaptureAvatarOverlay();
        Assert.NotSame(withAttachment.Objects, afterSpin.Objects);
        Assert.Equal(1, scene.OverlayBasisReuses);
    }

    private static long Ticks(double seconds)
    {
        return (long)(seconds * Stopwatch.Frequency);
    }

    private static void AddMovingObject(
        WorldScene scene,
        Guid id,
        Vector3 velocity,
        long motionTimestamp,
        Vector3 acceleration = default,
        Vector3 angularVelocity = default,
        uint parentLocalId = 0,
        byte attachmentPoint = 0)
    {
        scene.AddOrUpdate(new WorldSceneObject(
            id,
            LocalId: (uint)(Math.Abs(id.GetHashCode()) % 100000) + 1,
            parentLocalId,
            new Vector3(10, 20, 30),
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One)
        {
            Velocity = velocity,
            Acceleration = acceleration,
            AngularVelocity = angularVelocity,
            MotionTimestamp = motionTimestamp,
            AttachmentPoint = attachmentPoint,
            IsMoving = true,
        });
    }
}
