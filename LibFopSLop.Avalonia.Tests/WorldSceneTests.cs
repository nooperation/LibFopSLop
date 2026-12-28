using System.Numerics;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

[Collection(TextureCompressionSupportCollection.Name)]
public sealed class WorldSceneTests
{
    /// <summary>
    /// The scene drops decoded pixels eagerly only when the GL context accepts compressed uploads;
    /// unit tests have no context, so opt in for the tests that assert that behavior and restore it.
    /// </summary>
    private static IDisposable EnableCompressedUploads()
    {
        var previous = WorldTextureCompressionSupport.BcAvailable;
        WorldTextureCompressionSupport.BcAvailable = true;
        return new BcUploadRestore(previous);
    }

    private sealed class BcUploadRestore(bool previous) : IDisposable
    {
        public void Dispose() => WorldTextureCompressionSupport.BcAvailable = previous;
    }

    [Fact]
    public void CoordinateConversionPreservesRightHandedZUpScene()
    {
        var converted = SecondLifeCoordinates.ToRenderPosition(new Vector3(3, 5, 7));

        Assert.Equal(new Vector3(3, 7, -5), converted);
        var cross = Vector3.Cross(
            SecondLifeCoordinates.ToRenderDirection(Vector3.UnitX),
            SecondLifeCoordinates.ToRenderDirection(Vector3.UnitY));
        Assert.Equal(SecondLifeCoordinates.ToRenderDirection(Vector3.UnitZ), cross);
    }

    [Fact]
    public void TerrainPatchOffsetsMapNeighborRegionsIntoCurrentSceneSpace()
    {
        var current = ((ulong)1000 << 32) | 2000UL;
        var east = ((ulong)(1000 + WorldTerrainCoordinates.RegionSize) << 32) | 2000UL;
        var northEast = ((ulong)(1000 + WorldTerrainCoordinates.RegionSize) << 32)
            | (2000UL + WorldTerrainCoordinates.RegionSize);

        Assert.True(WorldTerrainCoordinates.TryGetPatchOffset(current, current, 16, out var sameX, out var sameY));
        Assert.Equal(0, sameX);
        Assert.Equal(0, sameY);
        Assert.True(WorldTerrainCoordinates.TryGetPatchOffset(current, east, 16, out var eastX, out var eastY));
        Assert.Equal(16, eastX);
        Assert.Equal(0, eastY);
        Assert.True(WorldTerrainCoordinates.TryGetPatchOffset(current, northEast, 16, out var diagonalX, out var diagonalY));
        Assert.Equal(16, diagonalX);
        Assert.Equal(16, diagonalY);
        Assert.False(WorldTerrainCoordinates.TryGetPatchOffset(
            current,
            ((ulong)(1000 + WorldTerrainCoordinates.RegionSize * 2) << 32) | 2000UL,
            16,
            out _,
            out _));
        Assert.False(WorldTerrainCoordinates.TryGetPatchOffset(
            current,
            ((ulong)(1000 + 200) << 32) | 2000UL,
            16,
            out _,
            out _));
    }

    [Fact]
    public void SceneOffsetsShiftNeighborRegionEntitiesIntoTheCurrentFrame()
    {
        var current = ((ulong)1000 << 32) | 2000UL;
        var east = ((ulong)(1000 + WorldTerrainCoordinates.RegionSize) << 32) | 2000UL;
        var south = ((ulong)1000 << 32) | (2000UL - WorldTerrainCoordinates.RegionSize);
        var northEast = ((ulong)(1000 + WorldTerrainCoordinates.RegionSize) << 32)
            | (2000UL + WorldTerrainCoordinates.RegionSize);

        Assert.True(WorldTerrainCoordinates.TryGetSceneOffset(current, current, out var same));
        Assert.Equal(Vector3.Zero, same);
        Assert.True(WorldTerrainCoordinates.TryGetSceneOffset(current, east, out var eastOffset));
        Assert.Equal(new Vector3(WorldTerrainCoordinates.RegionSize, 0, 0), eastOffset);
        Assert.True(WorldTerrainCoordinates.TryGetSceneOffset(current, south, out var southOffset));
        Assert.Equal(new Vector3(0, -WorldTerrainCoordinates.RegionSize, 0), southOffset);
        Assert.True(WorldTerrainCoordinates.TryGetSceneOffset(current, northEast, out var diagonalOffset));
        Assert.Equal(
            new Vector3(WorldTerrainCoordinates.RegionSize, WorldTerrainCoordinates.RegionSize, 0),
            diagonalOffset);
        // Two regions away is outside the child-agent range, and a handle that is not on the 256 m
        // region grid cannot be mapped.
        Assert.False(WorldTerrainCoordinates.TryGetSceneOffset(
            current,
            ((ulong)(1000 + WorldTerrainCoordinates.RegionSize * 2) << 32) | 2000UL,
            out _));
        Assert.False(WorldTerrainCoordinates.TryGetSceneOffset(
            current,
            ((ulong)(1000 + 128) << 32) | 2000UL,
            out _));
    }

    [Fact]
    public void ClassicMeshLodUsesProjectedObjectSizeAndCameraDistance()
    {
        var worldObject = new WorldSceneObject(
            Guid.NewGuid(),
            1,
            0,
            Vector3.Zero,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One);

        // LLVOVolume::calcLOD with the default factor 1: radius |0.5 * scale| = 0.866, the distance is
        // scaled by 0.9 and PI/3; tangents 2.07 / 0.09 / 0.05 / 0.01.
        Assert.Equal(3, WorldMeshBuilder.SelectMeshLod(worldObject with { Position = new Vector3(1, 0, 0) }, Vector3.Zero));
        Assert.Equal(2, WorldMeshBuilder.SelectMeshLod(worldObject with { Position = new Vector3(10, 0, 0) }, Vector3.Zero));
        Assert.Equal(1, WorldMeshBuilder.SelectMeshLod(worldObject with { Position = new Vector3(20, 0, 0) }, Vector3.Zero));
        Assert.Equal(0, WorldMeshBuilder.SelectMeshLod(worldObject with { Position = new Vector3(100, 0, 0) }, Vector3.Zero));
    }

    [Fact]
    public void CameraOrbitAndZoomRemainBoundedAndPreserveFollowAnchor()
    {
        var camera = new WorldCamera();
        var position = new Vector3(10, 20, 30);
        var heading = Vector3.UnitY;
        camera.Update(position, heading);

        camera.Orbit(20, 20);
        camera.Zoom(100);
        var close = camera.CaptureView();
        camera.Zoom(-200);
        var far = camera.CaptureView();

        Assert.Equal(position, close.Position);
        Assert.Equal(heading, close.Heading);
        Assert.InRange(close.OrbitPitch, -0.15f, 1.2f);
        // LLAgentCamera MIN_ZOOM_FRACTION/MAX_ZOOM_FRACTION: 0.25x and 8x the default rear-view offset.
        var defaultDistance = MathF.Sqrt(3f * 3f + 0.75f * 0.75f);
        Assert.Equal(defaultDistance * 0.25f, close.Distance, 3);
        Assert.Equal(defaultDistance * 8f, far.Distance, 3);
    }

    [Fact]
    public void DerenderedObjectsAreExcludedFromTheBuiltMesh()
    {
        var scene = new WorldScene();
        var visibleId = Guid.NewGuid();
        var hiddenId = Guid.NewGuid();
        scene.AddOrUpdate(CreateObject(visibleId, new Vector3(10, 10, 25)));
        scene.AddOrUpdate(CreateObject(hiddenId, new Vector3(20, 10, 25)));
        var camera = new Vector3(10, 10, 25);

        var full = WorldMeshBuilder.Build(scene.Capture(), camera, 64, includeAvatars: false);
        var filtered = WorldMeshBuilder.Build(
            scene.Capture(),
            camera,
            64,
            includeAvatars: false,
            hiddenObjects: new HashSet<Guid> { hiddenId });

        Assert.Contains(full.Vertices, vertex => vertex.ObjectId == hiddenId);
        Assert.DoesNotContain(filtered.Vertices, vertex => vertex.ObjectId == hiddenId);
        Assert.Contains(filtered.Vertices, vertex => vertex.ObjectId == visibleId);
    }

    [Fact]
    public void FlycamMousePitchIsInverted()
    {
        var camera = new WorldCamera();
        camera.EnterFlycam();

        // Pointer-down (positive deltaY) must raise the view; the old sign looked down.
        camera.FlycamLook(0, 400);
        var pose = camera.CapturePose();

        Assert.True(pose.Focus.Z > pose.Eye.Z);
    }

    [Fact]
    public void WheelZoomUsesTheOfficialQuarterPowerOfTwoStep()
    {
        var camera = new WorldCamera();
        camera.Update(new Vector3(10, 20, 30), Vector3.UnitY);
        var defaultDistance = camera.CaptureView().Distance;

        camera.WheelZoom(1);
        Assert.Equal(defaultDistance * MathF.Pow(2f, -0.25f), camera.CaptureView().Distance, 3);

        camera.WheelZoom(-1);
        Assert.Equal(defaultDistance, camera.CaptureView().Distance, 3);
    }

    [Fact]
    public void ZoomFieldOfViewUsesTheOfficialMultipliersAndClamps()
    {
        var camera = new WorldCamera();
        Assert.Equal(WorldCamera.DefaultFieldOfView, camera.FieldOfView, 4);

        // View.ZoomOut multiplies the default 60 degree angle by 1.2; ZoomIn divides it.
        camera.ZoomFieldOfView(1.2f);
        Assert.Equal(WorldCamera.DefaultFieldOfView * 1.2f, camera.FieldOfView, 4);
        camera.ZoomFieldOfView(1f / 1.2f);
        Assert.Equal(WorldCamera.DefaultFieldOfView, camera.FieldOfView, 4);

        // View.ZoomDefault restores 60 degrees from any zoom.
        camera.ZoomFieldOfView(1.2f);
        camera.ResetFieldOfView();
        Assert.Equal(WorldCamera.DefaultFieldOfView, camera.FieldOfView, 4);

        // MIN_FIELD_OF_VIEW / MAX_FIELD_OF_VIEW from llcamera.h; non-finite input falls back to 60.
        camera.FieldOfView = 0.0001f;
        Assert.Equal(WorldCamera.MinimumFieldOfView, camera.FieldOfView, 4);
        camera.FieldOfView = 1000f;
        Assert.Equal(WorldCamera.MaximumFieldOfView, camera.FieldOfView, 4);
        camera.FieldOfView = float.NaN;
        Assert.Equal(WorldCamera.DefaultFieldOfView, camera.FieldOfView, 4);
    }

    [Fact]
    public void AspectRatioClampFollowsCameraMinAndMaxView()
    {
        // A 16:9 window keeps 60 degrees and caps the vertical angle so the horizontal stays at 175.
        Assert.Equal(MathF.PI / 3f, WorldCamera.FieldOfViewForAspect(MathF.PI / 3f, 16f / 9f), 4);
        var wide = WorldCamera.FieldOfViewForAspect(170f * (MathF.PI / 180f), 16f / 9f);
        Assert.Equal((175f * (MathF.PI / 180f)) / (16f / 9f), wide, 4);

        // A narrow (portrait) window raises the minimum vertical angle so the horizontal stays at 5.
        var narrow = WorldCamera.FieldOfViewForAspect(3f * (MathF.PI / 180f), 0.5f);
        Assert.Equal((5f * (MathF.PI / 180f)) / 0.5f, narrow, 4);
        Assert.Equal(MathF.PI / 3f, WorldCamera.FieldOfViewForAspect(MathF.PI / 3f, 0.5f), 4);
        Assert.Equal(WorldCamera.MaximumFieldOfView, WorldCamera.FieldOfViewForAspect(MathF.PI / 3f, 0.01f), 4);
    }

    [Fact]
    public void FlycamKeepsItsOwnFieldOfViewWhileItOwnsTheCamera()
    {
        var camera = new WorldCamera();
        camera.FieldOfView = 0.6f;
        Assert.Equal(0.6f, camera.CaptureFieldOfView(), 4);

        camera.EnterFlycam();
        // LLFlycam::mView starts at the default angle and is untouched by the main camera's zoom.
        Assert.Equal(WorldCamera.DefaultFieldOfView, camera.CaptureFieldOfView(), 4);
        camera.ZoomFlycamFieldOfView(0.9f);
        Assert.Equal(WorldCamera.DefaultFieldOfView * 0.9f, camera.CaptureFieldOfView(), 4);
        Assert.Equal(0.6f, camera.FieldOfView, 4);

        camera.ExitFlycam();
        Assert.Equal(0.6f, camera.CaptureFieldOfView(), 4);
    }

    [Fact]
    public void DollyMatchesTheOfficialAltDragZoomCurve()
    {
        var camera = new WorldCamera();
        camera.Update(new Vector3(10, 20, 30), Vector3.UnitY);
        var initial = camera.CapturePose();
        camera.FocusAt(initial.Focus);
        var focused = camera.CapturePose();
        var radius = Vector3.Distance(focused.Eye, focused.Focus);

        camera.Dolly(10);
        camera.Advance(1f);
        var zoomed = camera.CapturePose();
        Assert.Equal(radius * MathF.Pow(0.99f, 10f), Vector3.Distance(zoomed.Eye, zoomed.Focus), 3);
    }

    [Fact]
    public void FocusAtAcceptsAPointCloseToTheEyeLikeTheOfficialCamera()
    {
        var camera = new WorldCamera();
        camera.Update(new Vector3(10, 20, 30), Vector3.UnitY);
        var pose = camera.CapturePose();
        var target = pose.Eye + Vector3.UnitZ * 0.05f;

        camera.FocusAt(target);
        camera.Advance(WorldCamera.TransitionSeconds);

        var focused = camera.CapturePose();
        Assert.Equal(target, focused.Focus);
        Assert.Equal(0.05f, Vector3.Distance(focused.Eye, focused.Focus), 3);
    }

    [Fact]
    public void FocusChangesGlideWithASmoothstepLikeTheOfficialCameraAnimation()
    {
        var camera = new WorldCamera();
        camera.Update(new Vector3(10, 20, 30), Vector3.UnitY);
        camera.Advance(1f);
        var start = camera.CapturePose();
        var target = start.Focus + new Vector3(4, 0, 0);

        camera.FocusAt(target);
        Assert.True(camera.IsTransitioning);
        // The eye stays put (Alt-click keeps the viewpoint); the focus glides over ZoomTime with llsmoothstep.
        Assert.Equal(start.Focus, camera.CapturePose().Focus);
        camera.Advance(WorldCamera.TransitionSeconds * 0.25f);
        var quarter = camera.CapturePose();
        Assert.Equal(start.Eye, quarter.Eye);
        Assert.Equal(start.Focus.X + (4f * 0.15625f), quarter.Focus.X, 3);
        camera.Advance(WorldCamera.TransitionSeconds);
        Assert.False(camera.IsTransitioning);
        Assert.Equal(target, camera.CapturePose().Focus);

        // Returning to the avatar glides back too.
        camera.FollowAvatar();
        Assert.True(camera.IsTransitioning);
        Assert.Equal(target, camera.CapturePose().Focus);
    }

    [Fact]
    public void RearViewLooksDownAtTheAvatarFromAboveItsHead()
    {
        // CameraOffsetRearView (-3, 0, 0.75) from mThirdPersonHeadOffset (0, 0, 1), FocusOffsetRearView (1, 0, 1).
        var camera = new WorldCamera();
        var position = new Vector3(100, 100, 30);
        camera.Update(position, Vector3.UnitX);
        camera.Advance(1f);
        var pose = camera.CapturePose();
        Assert.Equal(position.X - 3f, pose.Eye.X, 3);
        Assert.Equal(position.Z + 1.75f, pose.Eye.Z, 3);
        Assert.Equal(position + new Vector3(1, 0, 1), pose.Focus);
    }

    [Fact]
    public void FocusedOrbitClampsElevationJustInsideThePoles()
    {
        var camera = new WorldCamera();
        camera.Update(new Vector3(10, 20, 30), Vector3.UnitY);
        camera.FocusAt(camera.CapturePose().Focus);

        camera.Orbit(0, 100);
        camera.Advance(1f);
        var offset = camera.CapturePose().Eye - camera.CapturePose().Focus;
        var elevation = MathF.Asin(offset.Z / offset.Length());

        Assert.InRange(elevation, 1.5f, 1.5535f);
    }

    [Fact]
    public void CameraStartsAtOfficialRearViewOffsetsAndFocusesAheadOfAvatar()
    {
        var camera = new WorldCamera();
        var position = new Vector3(10, 20, 30);
        var heading = Vector3.UnitY;
        camera.Update(position, heading);

        var pose = WorldCamera.CalculateViewPose(camera.CaptureView());

        // CameraOffsetRearView is measured from mThirdPersonHeadOffset (0, 0, 1).
        AssertVector(position - heading * 3 + Vector3.UnitZ * 1.75f, pose.Eye);
        AssertVector(position + heading + Vector3.UnitZ, pose.Focus);
    }

    [Fact]
    public void CameraConstraintPlanePullsTheEyeInsideTheHalfPlane()
    {
        var camera = new WorldCamera();
        camera.Update(new Vector3(100, 100, 30), Vector3.UnitY);
        var free = camera.CapturePose();

        // A wall just behind the avatar's back (eye at y≈97.9): the official clamp keeps the eye
        // CAMERA_COLLIDE_EPSILON (0.1 m) outside the half-plane (llagentcamera.cpp:1940-1979).
        camera.ConstraintPlane = new Vector4(0, 1, 0, 98.5f);
        var constrained = camera.CapturePose();
        Assert.InRange(constrained.Eye.Y, 98.5f, 98.61f);
        Assert.Equal(constrained.Focus, free.Focus);

        camera.ConstraintPlane = null;
        AssertVector(free.Eye, camera.CapturePose().Eye);
    }

    [Fact]
    public void KeyboardCameraInputAppliesTheOfficialRates()
    {
        var camera = new WorldCamera();
        camera.Update(new Vector3(100, 100, 30), Vector3.UnitY);
        var initial = camera.CaptureView();
        var initialDistance = Vector3.Distance(camera.CapturePose().Eye, camera.CapturePose().Focus);

        // One second of held Alt+Right orbits 90 degrees (llagentcamera.cpp:1303).
        camera.ApplyCameraInput(WorldCameraInput.OrbitRight, 1f);
        var orbited = camera.CaptureView();
        Assert.Equal(initial.OrbitYaw + MathF.PI / 2f, orbited.OrbitYaw, 3);

        // One second of Alt+W dollies at the focus distance per second: 0.99^100 of the distance.
        camera.ApplyCameraInput(WorldCameraInput.ZoomIn, 1f);
        var zoomedDistance = Vector3.Distance(camera.CapturePose().Eye, camera.CapturePose().Focus);
        Assert.InRange(zoomedDistance / initialDistance, 0.35f, 0.38f);

        // Panning moves the focus instead of the orbit angles (5 m/s).
        var focus = camera.CapturePose().Focus;
        camera.ApplyCameraInput(WorldCameraInput.PanRight, 1f);
        var pannedFocus = camera.CapturePose().Focus;
        Assert.InRange(Vector3.Distance(focus, pannedFocus), 4.9f, 5.1f);
    }

    [Fact]
    public void CameraRollTiltsThePoseUpAxisAndResets()
    {
        var camera = new WorldCamera();
        camera.Update(new Vector3(100, 100, 30), Vector3.UnitY);
        var basePose = camera.CapturePose();
        Assert.Equal(new Vector3(0, 0, 1), basePose.Up);

        // Two seconds of Shift+E rolls 90 degrees (llagentcamera.cpp ROLL_RATE 45 deg/s).
        camera.ApplyCameraInput(WorldCameraInput.RollRight, 2f);
        var rolled = camera.CapturePose();
        // Rolling world-up 90 degrees about the (slightly pitched) view axis leaves only forward.z squared upward.
        var viewForward = Vector3.Normalize(basePose.Focus - basePose.Eye);
        Assert.Equal(viewForward.Z * viewForward.Z, MathF.Abs(Vector3.Dot(rolled.Up, new Vector3(0, 0, 1))), 3);
        Assert.Equal(basePose.Eye, rolled.Eye);
        Assert.Equal(basePose.Focus, rolled.Focus);

        camera.ResetRoll();
        Assert.Equal(new Vector3(0, 0, 1), camera.CapturePose().Up);
    }

    [Fact]
    public void MouselookPlacesTheEyeAtTheHeadLookingAlongTheHeading()
    {
        var camera = new WorldCamera();
        var position = new Vector3(100, 100, 30);
        var heading = new Vector3(MathF.Cos(0.5f), MathF.Sin(0.5f), 0.3f);
        camera.Update(position, heading);
        camera.Mouselook = true;

        var pose = camera.CapturePose();
        // The root is the simulator position (about pelvis height); the default eye sits ~0.7 m above it.
        Assert.Equal(position + new Vector3(0, 0, 0.7f), pose.Eye);
        var direction = Vector3.Normalize(pose.Focus - pose.Eye);
        Assert.InRange(Vector3.Dot(direction, Vector3.Normalize(heading)), 0.9999f, 1f);

        camera.Mouselook = false;
        Assert.True(Vector3.Distance(camera.CapturePose().Eye, position) > 2f);
    }

    [Fact]
    public void MouselookEyeHeightFollowsTheAnimatedHead()
    {
        var camera = new WorldCamera();
        var position = new Vector3(5, 6, 7);
        camera.Update(position, Vector3.UnitX);
        camera.Mouselook = true;
        Assert.Equal(position + new Vector3(0, 0, 0.7f), camera.CapturePose().Eye);

        // The posed eye joint replaces the default.
        camera.MouselookEyeHeight = 0.95f;
        Assert.Equal(position + new Vector3(0, 0, 0.95f), camera.CapturePose().Eye);

        // A non-finite height falls back to the default; absurd values clamp.
        camera.MouselookEyeHeight = float.NaN;
        Assert.Equal(0.7f, camera.MouselookEyeHeight);
        camera.MouselookEyeHeight = 20f;
        Assert.Equal(4f, camera.MouselookEyeHeight);
    }

    [Fact]
    public void ZoomingInAtTheMinimumFollowDistanceRequestsMouselook()
    {
        var camera = new WorldCamera();
        camera.Update(new Vector3(10, 20, 30), Vector3.UnitY);
        // Eight notches reach the official 0.25x minimum (2^(0.25 * 8) = 4).
        for (var notch = 0; notch < 8; notch++)
        {
            Assert.False(camera.WheelZoom(1));
        }

        // Turning the wheel in once more at the minimum asks the shell to enter mouselook.
        Assert.True(camera.WheelZoom(1));
        Assert.False(camera.WheelZoom(-1));
    }

    [Fact]
    public void ShiftAndControlWheelHeightTweaksMoveTheFocusAndTheCamera()
    {
        var camera = new WorldCamera();
        camera.Update(new Vector3(100, 100, 30), Vector3.UnitY);
        var baseline = camera.CapturePose();

        // Shift+wheel raises the focus point (FocusOffsetRearView z); the eye follows it.
        camera.AdjustFocusHeight(0.5f);
        var focused = camera.CapturePose();
        Assert.Equal(baseline.Focus + new Vector3(0, 0, 0.5f), focused.Focus);
        Assert.Equal(baseline.Eye + new Vector3(0, 0, 0.5f), focused.Eye);

        // Ctrl+wheel raises the camera relative to the focus (CameraOffsetRearView z).
        camera.AdjustCameraHeight(0.25f);
        var raised = camera.CapturePose();
        Assert.Equal(focused.Focus, raised.Focus);
        Assert.Equal(focused.Eye + new Vector3(0, 0, 0.25f), raised.Eye);
    }

    [Fact]
    public void TranslatingAFocusedCameraMovesEyeAndFocusTogether()
    {
        var camera = new WorldCamera();
        camera.Update(new Vector3(100, 100, 30), Vector3.UnitY);
        var initial = camera.CapturePose();
        camera.FocusAt(initial.Eye + Vector3.UnitX);
        camera.Advance(WorldCamera.TransitionSeconds);
        var focused = camera.CapturePose();

        // The viewport feeds a tracked object's per-frame delta here (mTrackFocusObject).
        camera.TranslateFocus(new Vector3(0, 3, 0));
        var moved = camera.CapturePose();
        Assert.Equal(focused.Focus + new Vector3(0, 3, 0), moved.Focus);
        Assert.Equal(focused.Eye + new Vector3(0, 3, 0), moved.Eye);
    }

    [Fact]
    public void FlycamFreesTheCameraAndMovesAtTheOfficialRates()
    {
        var camera = new WorldCamera();
        camera.Update(new Vector3(100, 100, 30), Vector3.UnitY);
        var third = camera.CapturePose();
        camera.EnterFlycam();
        var start = camera.CapturePose();
        Assert.Equal(third.Eye, start.Eye);
        var forward = Vector3.Normalize(start.Focus - start.Eye);
        Assert.InRange(Vector3.Dot(forward, Vector3.Normalize(third.Focus - third.Eye)), 0.9999f, 1.0001f);

        // MAX_FLYCAM_SPEED is 10 m/s (llagentcamera.cpp updateFlycam); LLFlycam caps a frame at 0.2 s.
        for (var frame = 0; frame < 5; frame++)
        {
            camera.ApplyFlycamInput(WorldFlycamInput.Forward, 0.2f);
        }

        var moved = camera.CapturePose();
        Assert.InRange(Vector3.Distance(moved.Eye, start.Eye), 9.99f, 10.01f);

        // YAW_RATE_FACTOR is 0.9 rad/s.
        for (var frame = 0; frame < 5; frame++)
        {
            camera.ApplyFlycamInput(WorldFlycamInput.YawLeft, 0.2f);
        }

        var turned = camera.CapturePose();
        var newForward = Vector3.Normalize(turned.Focus - turned.Eye);
        // Yaw turns about vertical; compare headings so the (pitched) default view does not shrink the angle.
        var flatBefore = Vector3.Normalize(forward with { Z = 0 });
        var flatAfter = Vector3.Normalize(newForward with { Z = 0 });
        var angle = MathF.Acos(Math.Clamp(Vector3.Dot(flatBefore, flatAfter), -1f, 1f));
        Assert.InRange(angle, 0.89f, 0.91f);

        camera.ExitFlycam();
        Assert.NotEqual(moved.Eye, camera.CapturePose().Eye);
    }

    [Fact]
    public void FlycamSpeedFactorRollAndUnrollFollowLLFlycam()
    {
        var camera = new WorldCamera();
        camera.Update(new Vector3(100, 100, 30), Vector3.UnitY);
        camera.EnterFlycam();
        var start = camera.CapturePose().Eye;
        camera.ApplyFlycamInput(WorldFlycamInput.None, new WorldFlycamAxes(1f, 0, 0, 0, 0, 0), 0.1f);
        var normal = Vector3.Distance(start, camera.CapturePose().Eye);
        camera.FlycamSpeedFactor = 5f;
        Assert.Equal(2f, camera.FlycamSpeedFactor);
        var before = camera.CapturePose().Eye;
        camera.ApplyFlycamInput(WorldFlycamInput.None, new WorldFlycamAxes(1f, 0, 0, 0, 0, 0), 0.1f);
        Assert.Equal(normal * 2f, Vector3.Distance(before, camera.CapturePose().Eye), 3);

        // Roll is ignored until Allow Roll; then 0.9 rad/s times the speed factor.
        camera.FlycamSpeedFactor = 1f;
        camera.ApplyFlycamInput(WorldFlycamInput.None, new WorldFlycamAxes(0, 0, 0, 0, 0, 0) { Roll = 1f }, 0.1f);
        Assert.Equal(0f, camera.RollAngle);
        camera.FlycamAllowRoll = true;
        camera.ApplyFlycamInput(WorldFlycamInput.None, new WorldFlycamAxes(0, 0, 0, 0, 0, 0) { Roll = 1f }, 0.1f);
        Assert.Equal(0.09f, camera.RollAngle, 4);

        // Unroll levels the roll over one second and blocks flycam input meanwhile.
        camera.StartUnroll();
        Assert.True(camera.IsUnrolling);
        camera.Advance(0.5f);
        Assert.Equal(0.045f, camera.RollAngle, 3);
        var held = camera.CapturePose().Eye;
        camera.ApplyFlycamInput(WorldFlycamInput.None, new WorldFlycamAxes(1f, 0, 0, 0, 0, 0), 0.1f);
        Assert.Equal(held, camera.CapturePose().Eye);
        camera.Advance(0.6f);
        Assert.False(camera.IsUnrolling);
        Assert.Equal(0f, camera.RollAngle);
    }

    [Fact]
    public void FlycamOrbitSweepsAroundAFixedFocalPointLikeLLFlycam()
    {
        var camera = new WorldCamera();
        camera.Update(new Vector3(100, 100, 30), Vector3.UnitY);
        camera.EnterFlycam();
        var start = camera.CapturePose();
        camera.SetFlycamOrbit(true, 10f);
        var focus = camera.FlycamOrbitFocus!.Value;
        Assert.Equal(10f, Vector3.Distance(start.Eye, focus), 3);

        // Truck sweeps around the focal point instead of strafing: the radius holds and the camera keeps facing it.
        camera.ApplyFlycamInput(WorldFlycamInput.None, new WorldFlycamAxes(0, 1f, 0, 0, 0, 0), 0.2f);
        var swept = camera.CapturePose();
        Assert.Equal(10f, Vector3.Distance(swept.Eye, focus), 3);
        Assert.True(Vector3.Distance(swept.Eye, start.Eye) > 0.5f);
        Assert.InRange(Vector3.Dot(Vector3.Normalize(swept.Focus - swept.Eye), Vector3.Normalize(focus - swept.Eye)), 0.9999f, 1.0001f);

        // Dolly forward is a radial rate (ORBIT_RADIAL_RATE_FACTOR 1): the radius shrinks by 1 - dt per step.
        camera.ApplyFlycamInput(WorldFlycamInput.None, new WorldFlycamAxes(1f, 0, 0, 0, 0, 0), 0.1f);
        Assert.Equal(9f, Vector3.Distance(camera.CapturePose().Eye, focus), 3);

        // Boom drags the focal point along with the camera.
        camera.ApplyFlycamInput(WorldFlycamInput.None, new WorldFlycamAxes(0, 0, 1f, 0, 0, 0), 0.1f);
        var boomed = camera.FlycamOrbitFocus!.Value;
        Assert.True(Vector3.Distance(boomed, focus) > 0.5f);
        Assert.Equal(9f, Vector3.Distance(camera.CapturePose().Eye, boomed), 3);

        // Releasing orbit makes Truck strafe again.
        camera.SetFlycamOrbit(false, 0f);
        Assert.Null(camera.FlycamOrbitFocus);
        var before = camera.CapturePose();
        camera.ApplyFlycamInput(WorldFlycamInput.None, new WorldFlycamAxes(0, 1f, 0, 0, 0, 0), 0.1f);
        var after = camera.CapturePose();
        Assert.InRange(Vector3.Dot(Vector3.Normalize(after.Focus - after.Eye), Vector3.Normalize(before.Focus - before.Eye)), 0.9999f, 1.0001f);
        Assert.Equal(1f, Vector3.Distance(after.Eye, before.Eye), 2);
    }

    [Fact]
    public void FlycamAnalogChannelsAddToKeysAndFollowLLFlycam()
    {
        var camera = new WorldCamera();
        camera.Update(new Vector3(100, 100, 30), Vector3.UnitY);
        camera.EnterFlycam();
        var start = camera.CapturePose();

        // Half-deflection dolly: 5 m/s.
        camera.ApplyFlycamInput(WorldFlycamInput.None, new WorldFlycamAxes(0.5f, 0, 0, 0, 0, 0), 0.2f);
        Assert.InRange(Vector3.Distance(camera.CapturePose().Eye, start.Eye), 0.99f, 1.01f);

        // A held key plus the stick clamps to full deflection; channels are not normalized together.
        var before = camera.CapturePose().Eye;
        camera.ApplyFlycamInput(WorldFlycamInput.Forward, new WorldFlycamAxes(1f, 1f, 0, 0, 0, 0), 0.1f);
        Assert.InRange(Vector3.Distance(camera.CapturePose().Eye, before), MathF.Sqrt(2) - 0.01f, MathF.Sqrt(2) + 0.01f);

        // A long frame is capped at 0.2 s.
        before = camera.CapturePose().Eye;
        camera.ApplyFlycamInput(WorldFlycamInput.None, new WorldFlycamAxes(0, 0, 1f, 0, 0, 0), 2f);
        // Boom follows the camera's up axis, so measure the distance rather than world Z.
        Assert.InRange(Vector3.Distance(camera.CapturePose().Eye, before), 1.99f, 2.01f);

        // Zoom in narrows the view by (175 - 5) degrees / 5 s, and rotation then slows with the view.
        var fov = camera.CaptureFieldOfView();
        camera.ApplyFlycamInput(WorldFlycamInput.None, new WorldFlycamAxes(0, 0, 0, 0, 0, 1f), 0.1f);
        Assert.Equal(fov - 0.1f * 170f * MathF.PI / 180f / 5f, camera.CaptureFieldOfView(), 4);
    }

    [Fact]
    public void AvatarSceneObjectsProduceVisibleHumanoidGeometryAndCanBeRemoved()
    {
        var id = Guid.NewGuid();
        var scene = new WorldScene();
        var avatar = new WorldSceneObject(
            id,
            100,
            0,
            new Vector3(128, 128, 24),
            Quaternion.Identity,
            new Vector3(1, 1, 1.5f),
            WorldPrimitiveShape.Avatar,
            Vector4.One);

        scene.AddOrUpdate(avatar);
        var mesh = WorldMeshBuilder.Build(scene.Capture(), avatar.Position, 10);

        Assert.NotEmpty(mesh.Indices);
        Assert.All(mesh.Vertices, vertex => Assert.Equal(id, vertex.ObjectId));
        scene.AddOrUpdate(avatar with { Position = avatar.Position + Vector3.UnitX });
        Assert.Equal(new Vector3(129, 128, 24), Assert.Single(scene.Capture().Objects).Position);
        Assert.True(scene.Remove(id));
        Assert.Empty(scene.Capture().Objects);
    }

    [Fact]
    public void TranslateAllRebasesRootsAndTerrainForARegionCrossing()
    {
        var scene = new WorldScene();
        var rootId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        scene.AddOrUpdate(new WorldSceneObject(
            rootId,
            10,
            0,
            new Vector3(1, 2, 3),
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One));
        scene.AddOrUpdate(new WorldSceneObject(
            childId,
            11,
            10,
            new Vector3(0.5f, 0, 0),
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One));
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 16, new float[16 * 16]));
        var revision = scene.Revision;

        scene.TranslateAll(new Vector3(WorldTerrainCoordinates.RegionSize, -WorldTerrainCoordinates.RegionSize, 0));

        var snapshot = scene.Capture();
        var root = snapshot.Objects.Single(worldObject => worldObject.Id == rootId);
        var child = snapshot.Objects.Single(worldObject => worldObject.Id == childId);
        Assert.Equal(new Vector3(257, -254, 3), root.Position);
        // Linked children keep their linkset-local transform; they follow the translated root.
        Assert.Equal(new Vector3(0.5f, 0, 0), child.Position);
        var terrain = Assert.Single(snapshot.Terrain);
        Assert.Equal(16, terrain.PatchX);
        Assert.Equal(-16, terrain.PatchY);
        Assert.True(snapshot.Revision > revision);
    }

    [Fact]
    public void ChildPrimUpdateInvalidatesOnlyTheCellsHoldingItsResolvedWorldPosition()
    {
        var scene = new WorldScene();
        var rootId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        // Root near the corner of cell (0, 0); the child's linkset-local +X offset puts it in cell (1, 0).
        scene.AddOrUpdate(new WorldSceneObject(
            rootId,
            10,
            0,
            new Vector3(31, 10, 0),
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One));
        scene.AddOrUpdate(new WorldSceneObject(
            childId,
            11,
            10,
            new Vector3(2, 0, 0),
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One));
        var before = scene.Capture();
        var rootCell = StaticCellTestHelper.RegionCell(0);
        var childCell = StaticCellTestHelper.RegionCell(1);

        // A colour change is not a motion-only update, so this exercises the static-cell marking path.
        scene.AddOrUpdate(new WorldSceneObject(
            childId,
            11,
            10,
            new Vector3(2, 0, 0),
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            new Vector4(0.5f, 0.5f, 0.5f, 1)));
        var after = scene.Capture();

        Assert.Equal(before.StaticCellEpoch, after.StaticCellEpoch);
        Assert.NotEqual(before.StaticCellSerials[childCell], after.StaticCellSerials[childCell]);
        Assert.Equal(before.StaticCellSerials[rootCell], after.StaticCellSerials[rootCell]);
    }

    [Fact]
    public void OrphanedChildUpdateMarksNoCellBecauseOrphansAreHidden()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldSceneObject(
            Guid.NewGuid(),
            10,
            0,
            new Vector3(31, 10, 0),
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One));
        var before = scene.Capture();

        // The parent local id 9999 is not streamed. The builders hide the orphan
        // (LLViewerObjectList::orphanize), so no cell holds it: neither the whole grid nor its
        // linkset-local fallback cell (40, 10) = (1, 0) needs a rebuild.
        scene.AddOrUpdate(new WorldSceneObject(
            Guid.NewGuid(),
            11,
            9999,
            new Vector3(40, 10, 0),
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One));
        var after = scene.Capture();

        Assert.Equal(before.StaticCellEpoch, after.StaticCellEpoch);
        Assert.Equal(before.StaticCellSerials[StaticCellTestHelper.RegionCell(1)], after.StaticCellSerials[StaticCellTestHelper.RegionCell(1)]);
    }

    [Fact]
    public void ArrivingParentInvalidatesTheResolvedCellsOfItsWaitingChildren()
    {
        var scene = new WorldScene();
        var childId = Guid.NewGuid();
        const uint rootLocalId = 20;
        // The child streams first: it is an orphan, hidden rather than drawn at its local +40 m
        // offset in cell (1, 0).
        scene.AddOrUpdate(new WorldSceneObject(
            childId,
            21,
            rootLocalId,
            new Vector3(40, 10, 0),
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One));
        var before = scene.Capture();

        // The root arrives at (100, 100): the child resolves to (140, 110), cell (4, 3) = 28.
        scene.AddOrUpdate(new WorldSceneObject(
            Guid.NewGuid(),
            rootLocalId,
            0,
            new Vector3(100, 100, 0),
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One));
        var after = scene.Capture();

        Assert.Equal(before.StaticCellEpoch, after.StaticCellEpoch);
        Assert.Equal(before.StaticCellSerials[StaticCellTestHelper.RegionCell(1)], after.StaticCellSerials[StaticCellTestHelper.RegionCell(1)]);
        Assert.NotEqual(before.StaticCellSerials[StaticCellTestHelper.RegionCell(28)], after.StaticCellSerials[StaticCellTestHelper.RegionCell(28)]);
    }

    [Fact]
    public void CollectObjectsWithGeometryFindsOnlyTheNamedAssets()
    {
        var scene = new WorldScene();
        var sculptMap = Guid.NewGuid();
        var other = Guid.NewGuid();
        var user = new WorldSceneObject(Guid.NewGuid(), 1, 0, new Vector3(10, 10, 20), Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Sphere, Vector4.One) { GeometryAssetId = sculptMap };
        scene.AddOrUpdate(user);
        scene.AddOrUpdate(new WorldSceneObject(Guid.NewGuid(), 2, 0, new Vector3(12, 10, 20), Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Sphere, Vector4.One) { GeometryAssetId = other });
        scene.AddOrUpdate(new WorldSceneObject(Guid.NewGuid(), 3, 0, new Vector3(14, 10, 20), Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Box, Vector4.One));

        var found = new List<WorldSceneObject>();
        scene.CollectObjectsWithGeometry(new HashSet<Guid> { sculptMap }, found);
        Assert.Equal(user.Id, Assert.Single(found).Id);
        scene.CollectObjectsWithGeometry(new HashSet<Guid>(), found);
        Assert.Empty(found);
    }

    [Fact]
    public void SeatedAvatarRootFollowsTheSeatAndHoversInItsOwnFrame()
    {
        // A seat tilted 90 degrees about X: the seat-local up axis points along world -Y.
        var tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
        var seat = new WorldSceneObject(Guid.NewGuid(), 100, 0, new Vector3(50, 60, 30), tilt, new Vector3(2, 2, 2), WorldPrimitiveShape.Box, Vector4.One);
        var avatar = new WorldSceneObject(Guid.NewGuid(), 200, 100, new Vector3(0, 0, 1), Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Avatar, Vector4.One)
        {
            AvatarHoverHeight = 0.5f,
        };
        var byLocalId = new Dictionary<uint, WorldSceneObject> { [100] = seat, [200] = avatar };

        var root = WorldAvatarRoot.FromObject(avatar, byLocalId);
        // Seat scale does not stretch the sit offset; hover follows the avatar's rotation (llvoavatar.cpp:4893-4899).
        var expected = new Vector3(50, 60, 30) + Vector3.Transform(new Vector3(0, 0, 1.5f), tilt);
        Assert.Equal(expected.X, root.Position.X, 4);
        Assert.Equal(expected.Y, root.Position.Y, 4);
        Assert.Equal(expected.Z, root.Position.Z, 4);
        Assert.True(root.Parented);
    }

    [Fact]
    public void AvatarHoverHeightRaisesTheRenderRootWithoutMovingTheSimulatorPosition()
    {
        var id = Guid.NewGuid();
        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldSceneObject(
            id,
            100,
            0,
            new Vector3(128, 128, 24),
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Avatar,
            Vector4.One));

        scene.SetAvatarHoverHeight(id, 1.5f);
        var snapshot = scene.Capture();
        var updated = Assert.Single(snapshot.Objects);
        Assert.Equal(new Vector3(128, 128, 24), updated.Position);
        Assert.Equal(1.5f, updated.AvatarHoverHeight);

        var root = WorldAvatarRoot.FromObject(updated, WorldSnapshotIndex.ObjectsByLocalId(snapshot));
        Assert.Equal(128f, root.Position.X, 4);
        Assert.Equal(128f, root.Position.Y, 4);
        Assert.Equal(25.5f, root.Position.Z, 4);

        // LLVOAvatar clamps hover to MIN_HOVER_Z..MAX_HOVER_Z (-3..3, llvoavatar.cpp:128-129).
        scene.SetAvatarHoverHeight(id, 10f);
        Assert.Equal(3f, scene.Capture().Objects[0].AvatarHoverHeight);
        scene.SetAvatarHoverHeight(id, -10f);
        Assert.Equal(-3f, scene.Capture().Objects[0].AvatarHoverHeight);
    }

    [Fact]
    public void HiddenAvatarSceneObjectsAreSkippedByTheWorldMesh()
    {
        var id = Guid.NewGuid();
        var scene = new WorldScene();
        var avatar = new WorldSceneObject(
            id,
            100,
            0,
            new Vector3(128, 128, 24),
            Quaternion.Identity,
            new Vector3(1, 1, 1.5f),
            WorldPrimitiveShape.Avatar,
            Vector4.One);
        scene.AddOrUpdate(avatar);

        var visible = WorldMeshBuilder.Build(scene.Capture(), avatar.Position, 10);
        var hidden = WorldMeshBuilder.Build(
            scene.Capture(),
            avatar.Position,
            10,
            hiddenAvatars: new HashSet<Guid> { id });

        Assert.NotEmpty(visible.Indices);
        // With nothing else in the scene the builder emits its checkerboard fallback, so assert on the
        // avatar's own vertices rather than an empty mesh.
        Assert.DoesNotContain(hidden.Vertices, vertex => vertex.ObjectId == id);
    }

    [Fact]
    public void AvatarShapeUsesOfficialTransmittedParameterIndicesAndBoundsProxyScale()
    {
        var parameters = new byte[27];
        parameters[0] = byte.MaxValue;
        parameters[25] = byte.MinValue;
        parameters[26] = byte.MinValue;

        Assert.True(WorldAvatarVisualParameters.TryGetProxyScale(parameters, out var shortScale));
        Assert.Equal(new Vector3(0.85f, 0.85f, 0.85f), shortScale);

        parameters[25] = byte.MaxValue;
        parameters[26] = byte.MaxValue;
        Assert.True(WorldAvatarVisualParameters.TryGetProxyScale(parameters, out var tallScale));
        Assert.Equal(new Vector3(1.15f, 1.15f, 1.15f), tallScale);

        Assert.True(WorldAvatarVisualParameters.TryGetProxyScale(parameters.AsSpan(0, 26), out var partialScale));
        Assert.Equal(new Vector3(1, 1, 1.15f), partialScale);
        Assert.False(WorldAvatarVisualParameters.TryGetProxyScale(parameters.AsSpan(0, 25), out var defaultScale));
        Assert.Equal(Vector3.One, defaultScale);
    }

    [Fact]
    public void AvatarProxyScaleChangesGeneratedWidthAndHeight()
    {
        var avatar = new WorldSceneObject(
            Guid.NewGuid(),
            100,
            0,
            Vector3.Zero,
            Quaternion.Identity,
            new Vector3(0.85f, 0.85f, 1.5f * 0.85f),
            WorldPrimitiveShape.Avatar,
            Vector4.One);
        var scene = new WorldScene();
        scene.AddOrUpdate(avatar);
        var shortMesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        scene.AddOrUpdate(avatar with { Scale = new Vector3(1.15f, 1.15f, 1.5f * 1.15f) });
        var tallMesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);
        var shortWidth = shortMesh.Vertices.Max(vertex => vertex.Position.X) - shortMesh.Vertices.Min(vertex => vertex.Position.X);
        var tallWidth = tallMesh.Vertices.Max(vertex => vertex.Position.X) - tallMesh.Vertices.Min(vertex => vertex.Position.X);
        var shortHeight = shortMesh.Vertices.Max(vertex => vertex.Position.Y) - shortMesh.Vertices.Min(vertex => vertex.Position.Y);
        var tallHeight = tallMesh.Vertices.Max(vertex => vertex.Position.Y) - tallMesh.Vertices.Min(vertex => vertex.Position.Y);

        Assert.True(tallWidth > shortWidth);
        Assert.True(tallHeight > shortHeight);
    }

    [Fact]
    public void AvatarProportionsDecodeTransmittedBodyShapeParameters()
    {
        var parameters = new byte[158];
        parameters[25] = byte.MaxValue;
        parameters[26] = byte.MaxValue;
        parameters[28] = byte.MaxValue;
        parameters[29] = byte.MaxValue;
        parameters[30] = byte.MaxValue;
        parameters[85] = byte.MaxValue;
        parameters[117] = byte.MaxValue;
        parameters[120] = byte.MaxValue;
        parameters[121] = byte.MaxValue;
        parameters[125] = byte.MaxValue;
        parameters[126] = byte.MaxValue;
        parameters[147] = byte.MaxValue;
        parameters[157] = byte.MaxValue;

        Assert.True(WorldAvatarVisualParameters.TryGetProportions(parameters, out var proportions));
        Assert.True(proportions.HeightScale > 1);
        Assert.True(proportions.ThicknessScale > 1);
        Assert.True(proportions.ShoulderScale > 1);
        Assert.True(proportions.HipWidthScale > 1);
        Assert.True(proportions.TorsoScale > 1);
        Assert.True(proportions.LegScale > 1);
        Assert.True(proportions.ArmScale > 1);
        Assert.True(proportions.NeckLengthScale > 1);
        Assert.True(proportions.NeckThicknessScale > 1);
        Assert.True(proportions.HeadScale > 1);
        Assert.True(proportions.HeadLengthScale > 1);
        Assert.True(proportions.HandScale > 1);
        Assert.True(proportions.FootScale > 1);

        Assert.False(WorldAvatarVisualParameters.TryGetProportions([], out var neutral));
        Assert.Equal(WorldAvatarProportions.Neutral, neutral);
    }

    [Fact]
    public void AvatarBodyProportionsChangeProxyGeometry()
    {
        var neutral = new WorldSceneObject(
            Guid.NewGuid(),
            100,
            0,
            Vector3.Zero,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Avatar,
            Vector4.One);
        var broad = neutral with
        {
            Avatar = new WorldAvatarProportions(1, 1, 1.2f, 1.2f, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1),
        };
        var scene = new WorldScene();
        scene.AddOrUpdate(neutral);
        var narrowMesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);
        scene.AddOrUpdate(broad);
        var broadMesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        var narrowWidth = narrowMesh.Vertices.Max(vertex => vertex.Position.X) - narrowMesh.Vertices.Min(vertex => vertex.Position.X);
        var broadWidth = broadMesh.Vertices.Max(vertex => vertex.Position.X) - broadMesh.Vertices.Min(vertex => vertex.Position.X);
        Assert.True(broadWidth > narrowWidth);
    }

    [Fact]
    public void AvatarProxyBuildsDetailedLowPolyGeometryWithValidNormals()
    {
        var avatar = new WorldSceneObject(
            Guid.NewGuid(),
            100,
            0,
            Vector3.Zero,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Avatar,
            Vector4.One);
        var scene = new WorldScene();
        scene.AddOrUpdate(avatar);

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        Assert.True(mesh.Vertices.Length > 500);
        Assert.All(mesh.Vertices, vertex =>
        {
            Assert.InRange(vertex.Normal.Length(), 0.99f, 1.01f);
        });

        for (var index = 0; index < mesh.Indices.Length; index += 3)
        {
            var first = mesh.Vertices[checked((int)mesh.Indices[index])];
            var second = mesh.Vertices[checked((int)mesh.Indices[index + 1])];
            var third = mesh.Vertices[checked((int)mesh.Indices[index + 2])];
            var faceNormal = Vector3.Cross(second.Position - first.Position, third.Position - first.Position);
            if (faceNormal.LengthSquared() > 0.000001f)
            {
                Assert.True(Vector3.Dot(faceNormal, first.Normal + second.Normal + third.Normal) > 0);
            }
        }
    }

    [Fact]
    public void AvatarProxyUsesBakedHeadUpperAndLowerMaterialSlots()
    {
        var headTexture = Guid.NewGuid();
        var upperTexture = Guid.NewGuid();
        var lowerTexture = Guid.NewGuid();
        var materials = Enumerable.Range(0, ObjectSurfaceCodec.MaximumFaceCount)
            .Select(_ => new WorldSurfaceMaterial())
            .ToArray();
        materials[8] = new WorldSurfaceMaterial { TextureId = headTexture };
        materials[9] = new WorldSurfaceMaterial { TextureId = upperTexture };
        materials[10] = new WorldSurfaceMaterial { TextureId = lowerTexture };
        var avatar = new WorldSceneObject(
            Guid.NewGuid(),
            100,
            0,
            Vector3.Zero,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Avatar,
            Vector4.One)
        {
            FaceMaterials = materials,
        };
        var scene = new WorldScene();
        scene.AddOrUpdate(avatar);

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        Assert.Equal(3, mesh.Batches.Count);
        Assert.Contains(mesh.Batches, batch => batch.Material.TextureId == headTexture);
        Assert.Contains(mesh.Batches, batch => batch.Material.TextureId == upperTexture);
        Assert.Contains(mesh.Batches, batch => batch.Material.TextureId == lowerTexture);
        Assert.All(mesh.Vertices, vertex =>
        {
            Assert.InRange(vertex.TextureCoordinate.X, 0, 1);
            Assert.InRange(vertex.TextureCoordinate.Y, 0, 1);
        });
    }

    [Fact]
    public void FixtureResolvesRotatedLinkedChildWithoutParentScale()
    {
        var snapshot = WorldSceneFixture.Create().Capture();
        var objects = snapshot.Objects.ToDictionary(worldObject => worldObject.LocalId);
        var child = objects[101];

        var transform = SecondLifeCoordinates.ResolveObjectTransform(child, objects);
        var childCenter = Vector3.Transform(Vector3.Zero, transform);

        AssertVector(new Vector3(128 + 3 / MathF.Sqrt(2), 128 + 3 / MathF.Sqrt(2), 23), childCenter);
        Assert.Equal(4, snapshot.Terrain.Count);
    }

    [Fact]
    public void FixtureCrowdAddsSyntheticAvatarsWithGeometry()
    {
        var scene = WorldSceneFixture.Create(crowdAvatars: 9);
        var snapshot = scene.Capture();
        var crowd = snapshot.Objects
            .Where(worldObject => worldObject.Shape == WorldPrimitiveShape.Avatar
                && worldObject.Id != WorldSceneFixture.SelfAvatarId)
            .ToArray();
        Assert.Equal(9, crowd.Length);
        Assert.Equal(9, crowd.Select(worldObject => worldObject.Id).Distinct().Count());
        var geometries = scene.CaptureAvatarGeometry();
        Assert.All(crowd, avatar => Assert.True(geometries.ContainsKey(avatar.Id)));
        Assert.All(crowd, avatar => Assert.True(avatar.Position.X > 128f));
    }

    [Fact]
    public void FixtureWithoutCrowdHasOnlyTheSelfAvatar()
    {
        var snapshot = WorldSceneFixture.Create(crowdAvatars: 0).Capture();
        Assert.Single(snapshot.Objects, worldObject => worldObject.Shape == WorldPrimitiveShape.Avatar);
    }

    [Fact]
    public void FixtureResolvesNestedLinkedChild()
    {
        var snapshot = WorldSceneFixture.Create().Capture();
        var objects = snapshot.Objects.ToDictionary(worldObject => worldObject.LocalId);
        var root = objects[100];
        var child = objects[101];
        var nested = objects[102];
        var childRelative = Vector3.Transform(nested.Position, child.Rotation) + child.Position;
        var expected = Vector3.Transform(childRelative, root.Rotation) + root.Position;

        var transform = SecondLifeCoordinates.ResolveObjectTransform(nested, objects);
        var actual = Vector3.Transform(Vector3.Zero, transform);

        AssertVector(expected, actual);
    }

    [Fact]
    public void AvatarAttachmentsSitOnTheAvatarTransform()
    {
        var avatar = new WorldSceneObject(
            Guid.NewGuid(),
            100,
            0,
            new Vector3(10, 10, 20),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2),
            Vector3.One,
            WorldPrimitiveShape.Avatar,
            Vector4.One);
        var attachment = CreateObject(Guid.NewGuid(), new Vector3(0.2f, 0, 1.2f)) with
        {
            LocalId = 5,
            ParentLocalId = avatar.LocalId,
        };
        var objects = new Dictionary<uint, WorldSceneObject>
        {
            [avatar.LocalId] = avatar,
            [attachment.LocalId] = attachment,
        };

        var transform = SecondLifeCoordinates.ResolveObjectTransform(attachment, objects);
        var position = Vector3.Transform(Vector3.Zero, transform);

        AssertVector(new Vector3(10, 10.2f, 21.2f), position);
    }

    [Fact]
    public void MissingLinkedParentUsesChildTransform()
    {
        var child = CreateObject(Guid.NewGuid(), new Vector3(3, 4, 5)) with
        {
            LocalId = 10,
            ParentLocalId = 999,
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.4f),
        };
        var objects = new Dictionary<uint, WorldSceneObject> { [child.LocalId] = child };

        var transform = SecondLifeCoordinates.ResolveObjectTransform(child, objects);
        var actual = Vector3.Transform(Vector3.Zero, transform);

        AssertVector(child.Position, actual);
    }

    [Fact]
    public void CyclicLinkedParentsTerminateWithFiniteTransform()
    {
        var first = CreateObject(Guid.NewGuid(), new Vector3(1, 0, 0)) with
        {
            LocalId = 10,
            ParentLocalId = 11,
        };
        var second = CreateObject(Guid.NewGuid(), new Vector3(0, 2, 0)) with
        {
            LocalId = 11,
            ParentLocalId = 10,
        };
        var objects = new Dictionary<uint, WorldSceneObject>
        {
            [first.LocalId] = first,
            [second.LocalId] = second,
        };

        var transform = SecondLifeCoordinates.ResolveObjectTransform(first, objects);

        Assert.All(MatrixValues(transform), value => Assert.True(float.IsFinite(value)));
    }

    [Fact]
    public void SceneAddUpdateRemoveAndClearAreDeterministic()
    {
        var scene = new WorldScene();
        var id = new Guid("33333333-3333-3333-3333-333333333333");
        var original = CreateObject(id, new Vector3(1, 2, 3));
        var updated = original with { Position = new Vector3(4, 5, 6) };

        scene.AddOrUpdate(original);
        var added = scene.Capture();
        scene.AddOrUpdate(updated);
        var changed = scene.Capture();
        var removed = scene.Remove(id);
        var afterRemove = scene.Capture();
        scene.Clear();
        var cleared = scene.Capture();

        Assert.Equal(original, Assert.Single(added.Objects));
        var changedObject = Assert.Single(changed.Objects);
        Assert.Equal(updated.Position, changedObject.Position);
        Assert.True(changedObject.IsMoving);
        Assert.True(removed);
        Assert.Empty(afterRemove.Objects);
        Assert.True(changed.Revision > added.Revision);
        Assert.True(cleared.Generation > afterRemove.Generation);
        Assert.False(scene.IsCurrent(afterRemove.Revision, afterRemove.Generation));
        Assert.True(scene.IsCurrent(cleared.Revision, cleared.Generation));
    }

    [Fact]
    public void ClearingForARegionCrossingKeepsTheSelfAvatarAndWornLinksets()
    {
        var scene = new WorldScene();
        var selfId = new Guid("55555555-5555-5555-5555-555555555555");
        var attachmentId = new Guid("66666666-6666-6666-6666-666666666666");
        var childId = new Guid("77777777-7777-7777-7777-777777777777");
        var otherId = new Guid("88888888-8888-8888-8888-888888888888");
        var preservedTextureId = new Guid("99999999-9999-9999-9999-999999999999");
        var droppedTextureId = new Guid("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

        var avatar = CreateObject(selfId, Vector3.Zero) with
        {
            LocalId = 10,
            Shape = WorldPrimitiveShape.Avatar,
        };
        var attachment = CreateObject(attachmentId, new Vector3(1, 2, 3)) with
        {
            LocalId = 11,
            ParentLocalId = 10,
            AttachmentPoint = 5,
            FaceMaterials = [new WorldSurfaceMaterial { TextureId = preservedTextureId }],
        };
        var attachmentChild = CreateObject(childId, new Vector3(1, 2, 4)) with
        {
            LocalId = 12,
            ParentLocalId = 11,
        };
        var other = CreateObject(otherId, new Vector3(50, 50, 50)) with { LocalId = 20 };
        scene.AddOrUpdate(avatar);
        scene.AddOrUpdate(attachment);
        scene.AddOrUpdate(attachmentChild);
        scene.AddOrUpdate(other);
        scene.ApplyTexture(new WorldTextureAsset(preservedTextureId, 1, 1, [0, 0, 0, 255], false));
        scene.ApplyTexture(new WorldTextureAsset(droppedTextureId, 1, 1, [0, 0, 0, 255], false));
        var before = scene.Capture();

        scene.ClearPreservingSelfAvatar(selfId);

        var snapshot = scene.Capture();
        Assert.True(snapshot.Generation > before.Generation);
        Assert.Equal(3, snapshot.Objects.Count);
        Assert.DoesNotContain(snapshot.Objects, worldObject => worldObject.Id == otherId);
        Assert.Contains(snapshot.Objects, worldObject => worldObject.Id == selfId);
        Assert.Contains(snapshot.Objects, worldObject => worldObject.Id == attachmentId);
        Assert.Contains(snapshot.Objects, worldObject => worldObject.Id == childId);

        var preservedChild = Assert.Single(snapshot.Objects, worldObject => worldObject.Id == childId);
        var preservedAttachment = Assert.Single(snapshot.Objects, worldObject => worldObject.Id == attachmentId);
        Assert.Equal(11u, attachment.LocalId);
        Assert.NotEqual(11u, preservedAttachment.LocalId);
        Assert.True(scene.TryGetObjectByLocalId(preservedChild.ParentLocalId, out var resolvedParent));
        Assert.Equal(preservedAttachment, resolvedParent);

        Assert.True(snapshot.Textures.ContainsKey(preservedTextureId));
        Assert.False(snapshot.Textures.ContainsKey(droppedTextureId));
    }

    [Fact]
    public void ClearingWithoutASelfAvatarDropsEverything()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        scene.AddOrUpdate(CreateObject(id, Vector3.Zero));

        scene.ClearPreservingSelfAvatar(Guid.Empty);

        Assert.Empty(scene.Capture().Objects);
    }

    [Fact]
    public void StaleRevisionStillBelongsToTheCurrentSceneGeneration()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero));
        var snapshot = scene.Capture();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.UnitX));

        Assert.False(scene.IsCurrent(snapshot.Revision, snapshot.Generation));
        Assert.True(scene.IsCurrentGeneration(snapshot.Generation));

        scene.Clear();
        Assert.False(scene.IsCurrentGeneration(snapshot.Generation));
    }

    [Fact]
    public void DuplicateObjectUpdateDoesNotInvalidatePreparedGeometry()
    {
        var scene = new WorldScene();
        var worldObject = CreateObject(new Guid("44444444-4444-4444-4444-444444444444"), new Vector3(1, 2, 3));
        scene.AddOrUpdate(worldObject);
        var beforeDuplicate = scene.Capture();

        scene.AddOrUpdate(worldObject);

        Assert.True(scene.IsCurrent(beforeDuplicate.Revision, beforeDuplicate.Generation));
    }

    [Fact]
    public void FixtureBuildsTerrainAndOpaquePrimGeometry()
    {
        var scene = WorldSceneFixture.Create().Capture();

        var mesh = WorldMeshBuilder.Build(scene, new Vector3(128, 128, 25), 96);

        Assert.NotEmpty(mesh.Vertices);
        Assert.NotEmpty(mesh.Indices);
        Assert.True(mesh.Indices.Length % 3 == 0);
    }

    [Fact]
    public void FixtureGeometryRetainsIdentityForRootAndLinkedChildPrims()
    {
        var snapshot = WorldSceneFixture.Create().Capture();
        var mesh = WorldMeshBuilder.Build(snapshot, new Vector3(128, 128, 25), 96);
        var rootId = snapshot.Objects.Single(worldObject => worldObject.LocalId == 100).Id;
        var childId = snapshot.Objects.Single(worldObject => worldObject.LocalId == 101).Id;

        Assert.Contains(mesh.Vertices, vertex => vertex.ObjectId == rootId);
        Assert.Contains(mesh.Vertices, vertex => vertex.ObjectId == childId);
        Assert.Contains(mesh.Vertices, vertex => vertex.ObjectId == Guid.Empty);
    }

    [Fact]
    public void AdjacentTerrainPatchesContainTrianglesAcrossTheirSharedEdge()
    {
        var scene = WorldSceneFixture.Create().Capture();
        var mesh = WorldMeshBuilder.Build(scene, new Vector3(128, 128, 25), 96);
        var crossesEastEdge = false;
        for (var index = 0; index < mesh.Indices.Length; index += 3)
        {
            var x0 = mesh.Vertices[mesh.Indices[index]].Position.X;
            var x1 = mesh.Vertices[mesh.Indices[index + 1]].Position.X;
            var x2 = mesh.Vertices[mesh.Indices[index + 2]].Position.X;
            var minimum = MathF.Min(x0, MathF.Min(x1, x2));
            var maximum = MathF.Max(x0, MathF.Max(x1, x2));
            if (minimum < 128 && maximum >= 128)
            {
                crossesEastEdge = true;
                break;
            }
        }

        Assert.True(crossesEastEdge);
    }

    [Fact]
    public void MissingTerrainNeighborDoesNotCreateUnknownCells()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 16, new float[16 * 16]));

        var mesh = WorldMeshBuilder.Build(scene.Capture(), new Vector3(8, 8, 5), 63);

        Assert.All(mesh.Vertices, vertex => Assert.True(vertex.Position.X <= 15));
    }

    [Fact]
    public void NearTerrainKeepsFullDetailAtLongDrawDistances()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 16, new float[16 * 16]));

        var nearAtShortRange = WorldMeshBuilder.Build(scene.Capture(), new Vector3(8, 8, 5), 63);
        var nearAtLongRange = WorldMeshBuilder.Build(scene.Capture(), new Vector3(8, 8, 5), 512);

        // Detail follows the patch's distance from the camera, not the draw distance: the ground
        // under the camera keeps its 1 m grid even when far terrain is visible out to 512 m.
        Assert.Equal(nearAtShortRange.Vertices.Length, nearAtLongRange.Vertices.Length);
        Assert.Equal(nearAtShortRange.Indices.Length, nearAtLongRange.Indices.Length);
    }

    [Fact]
    public void FarTerrainCoarsensWithCameraDistance()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldTerrainPatch(8, 0, 16, new float[16 * 16]));

        // The patch centre (136, 8) is 128 m from the camera, past the stride-4 threshold.
        var far = WorldMeshBuilder.Build(scene.Capture(), new Vector3(8, 8, 5), 512);

        Assert.True(far.Indices.Length > 0);
        Assert.True(far.Vertices.Length < 16 * 16);
    }

    [Fact]
    public void LegacyFoliageBuildsSpeciesTexturedDoubleSidedGeometry()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            Shape = WorldPrimitiveShape.Tree,
            Variant = 3, // Palm 1: one trunk level with three branches and leaves
        });
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(2, 0, 0)) with
        {
            LocalId = 2,
            Shape = WorldPrimitiveShape.Grass,
            Variant = 1,
            // Large enough that LLVOGrass::updateLOD keeps all 32 blades at 2 m; the grass blade
            // count is projected-size driven, so a unit-scale patch this close would emit 2.
            Scale = new Vector3(12f, 12f, 12f),
        });

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        // Palm 1: one nearest-LOD branch cylinder (10-slice grid: 9*9*6 = 486 indices) plus three leaf
        // clusters (two crossed double-sided quads, 24 indices each); grass: 32 double-sided blades
        // (12 indices each).
        Assert.True(mesh.Indices.Length >= 486 + (3 * 24) + (32 * 12));
        Assert.All(mesh.Vertices, vertex => Assert.True(IsFinite(vertex.Position)));
        // Grass blades sample the whole species map; tree leaves sample the 0.52..0.98 leaf region and
        // the trunk the left half.
        Assert.Contains(mesh.Vertices, vertex => vertex.TextureCoordinate == Vector2.Zero);
        Assert.Contains(mesh.Vertices, vertex => vertex.TextureCoordinate.X is >= 0.52f and <= 0.98f);
        Assert.Contains(mesh.Vertices, vertex => vertex.TextureCoordinate.X <= 0.49f);
    }

    [Fact]
    public void ObjectGeometryRetainsTextureCoordinatesThroughTheThirdSet()
    {
        var textureCoordinates = new[] { Vector2.Zero, Vector2.UnitX, Vector2.UnitY };
        var textureCoordinates1 = new[] { new Vector2(0.1f, 0.2f), new Vector2(0.3f, 0.4f), new Vector2(0.5f, 0.6f) };
        var textureCoordinates2 = new[] { new Vector2(0.2f, 0.3f), new Vector2(0.4f, 0.5f), new Vector2(0.6f, 0.7f) };
        var textureCoordinates3 = new[] { new Vector2(0.3f, 0.4f), new Vector2(0.5f, 0.6f), new Vector2(0.7f, 0.8f) };
        var geometry = new WorldObjectMesh(
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            textureCoordinates,
            [0, 1, 2])
        {
            TextureCoordinates1 = textureCoordinates1,
            TextureCoordinates2 = textureCoordinates2,
            TextureCoordinates3 = textureCoordinates3,
        };
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with { Geometry = geometry });

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        Assert.Equal(textureCoordinates1, mesh.Vertices.Select(vertex => vertex.TextureCoordinate1));
        Assert.Equal(textureCoordinates2, mesh.Vertices.Select(vertex => vertex.TextureCoordinate2));
        Assert.Equal(textureCoordinates3, mesh.Vertices.Select(vertex => vertex.TextureCoordinate3));
    }

    [Fact]
    public void TextureEntryTintAndFullbrightSurviveMeshGeometryComposition()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var faceTexture = Guid.NewGuid();
        var tint = new Vector4(0.9f, 0.15f, 0.25f, 1);
        var meshMaterial = new WorldSurfaceMaterial
        {
            TextureId = Guid.NewGuid(),
            NormalTextureId = Guid.NewGuid(),
            PbrMetallicRoughnessTextureId = Guid.NewGuid(),
            Metallic = 0.7f,
            Roughness = 0.25f,
        };
        var geometry = new WorldObjectMesh(
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
            [0, 1, 2])
        {
            Materials = [meshMaterial],
        };

        scene.AddOrUpdate(CreateObject(id, Vector3.Zero) with
        {
            GeometryAssetId = assetId,
            GeometryType = 5,
            FaceMaterials = [new WorldSurfaceMaterial { TextureId = faceTexture, Color = tint, Fullbright = true }],
        });

        Assert.True(scene.ApplyGeometry(id, assetId, geometry, 2));
        var applied = Assert.Single(scene.Capture().Objects);
        var appliedFace = Assert.Single(applied.FaceMaterials);
        Assert.Equal(tint, appliedFace.Color);
        Assert.True(appliedFace.Fullbright);
        Assert.Equal(meshMaterial.NormalTextureId, appliedFace.NormalTextureId);
        Assert.Equal(meshMaterial.PbrMetallicRoughnessTextureId, appliedFace.PbrMetallicRoughnessTextureId);

        var updatedTint = new Vector4(0.1f, 0.8f, 0.3f, 1);
        scene.AddOrUpdate(applied with
        {
            Position = new Vector3(2, 0, 0),
            Geometry = null,
            FaceMaterials = [new WorldSurfaceMaterial { TextureId = faceTexture, Color = updatedTint, Fullbright = true }],
        });

        var moved = Assert.Single(scene.Capture().Objects);
        Assert.Same(geometry, moved.Geometry);
        var movedFace = Assert.Single(moved.FaceMaterials);
        Assert.Equal(updatedTint, movedFace.Color);
        Assert.True(movedFace.Fullbright);
        Assert.Equal(meshMaterial.NormalTextureId, movedFace.NormalTextureId);
    }

    [Fact]
    public void MeshMaterialMapsSurviveTextureEntryOverlay()
    {
        var meshMaterial = new WorldSurfaceMaterial
        {
            TextureId = Guid.NewGuid(),
            NormalTextureId = Guid.NewGuid(),
            NormalScale = 0.6f,
            SpecularTextureId = Guid.NewGuid(),
            SpecularStrength = 0.4f,
            PbrMetallicRoughnessTextureId = Guid.NewGuid(),
            Metallic = 0.65f,
            Roughness = 0.3f,
            PbrEmissiveTextureId = Guid.NewGuid(),
            EmissiveColor = new Vector3(0.2f, 0.4f, 0.6f),
            OcclusionTextureId = Guid.NewGuid(),
            OcclusionStrength = 0.75f,
            AlphaMode = WorldAlphaMode.Blend,
            DoubleSided = true,
        };
        var textureEntry = new WorldSurfaceMaterial
        {
            Color = new Vector4(0.5f, 0.25f, 0.125f, 1),
            Fullbright = true,
            Glow = 0.3f,
        };

        var composed = Assert.Single(WorldScene.ComposeMeshMaterials([meshMaterial], [textureEntry]));

        Assert.Equal(textureEntry.Color, composed.Color);
        Assert.True(composed.Fullbright);
        Assert.Equal(textureEntry.Glow, composed.Glow);
        Assert.Equal(meshMaterial.TextureId, composed.TextureId);
        Assert.Equal(meshMaterial.NormalTextureId, composed.NormalTextureId);
        Assert.Equal(meshMaterial.NormalScale, composed.NormalScale);
        Assert.Equal(meshMaterial.SpecularTextureId, composed.SpecularTextureId);
        Assert.Equal(meshMaterial.SpecularStrength, composed.SpecularStrength);
        Assert.Equal(meshMaterial.PbrMetallicRoughnessTextureId, composed.PbrMetallicRoughnessTextureId);
        Assert.Equal(meshMaterial.Metallic, composed.Metallic);
        Assert.Equal(meshMaterial.Roughness, composed.Roughness);
        Assert.Equal(meshMaterial.PbrEmissiveTextureId, composed.PbrEmissiveTextureId);
        Assert.Equal(meshMaterial.EmissiveColor, composed.EmissiveColor);
        Assert.Equal(meshMaterial.OcclusionTextureId, composed.OcclusionTextureId);
        Assert.Equal(meshMaterial.OcclusionStrength, composed.OcclusionStrength);
        Assert.Equal(WorldAlphaMode.Blend, composed.AlphaMode);
        Assert.True(composed.DoubleSided);
    }

    [Fact]
    public void MeshMaterialCompositionCoversTheOverlappingFaceIndices()
    {
        var first = new WorldSurfaceMaterial
        {
            TextureId = Guid.NewGuid(),
            NormalTextureId = Guid.NewGuid(),
            Metallic = 0.4f,
        };
        var second = new WorldSurfaceMaterial
        {
            TextureId = Guid.NewGuid(),
            Roughness = 0.2f,
        };
        var firstTint = new WorldSurfaceMaterial { Color = new Vector4(1, 0, 0, 1) };

        var shorterTextureEntry = WorldScene.ComposeMeshMaterials([first, second], [firstTint]);
        Assert.Equal(2, shorterTextureEntry.Count);
        Assert.Equal(firstTint.Color, shorterTextureEntry[0].Color);
        Assert.Equal(first.NormalTextureId, shorterTextureEntry[0].NormalTextureId);
        Assert.Equal(second, shorterTextureEntry[1]);

        // A TextureEntry face beyond the mesh's material slots has no geometry to apply to.
        var longerTextureEntry = WorldScene.ComposeMeshMaterials([first], [firstTint, new WorldSurfaceMaterial { Fullbright = true }]);
        var single = Assert.Single(longerTextureEntry);
        Assert.Equal(firstTint.Color, single.Color);
        Assert.False(single.Fullbright);
    }

    [Fact]
    public void DefaultTextureEntryLeavesMeshMaterialsUnchanged()
    {
        IReadOnlyList<WorldSurfaceMaterial> meshMaterials =
        [
            new WorldSurfaceMaterial
            {
                TextureId = Guid.NewGuid(),
                NormalTextureId = Guid.NewGuid(),
                Metallic = 0.5f,
                Roughness = 0.4f,
            },
        ];
        var defaultTextureId = new Guid("89556747-24cb-43ed-920b-47caed15465f");

        Assert.Same(meshMaterials, WorldScene.ComposeMeshMaterials(meshMaterials, []));
        Assert.Same(meshMaterials, WorldScene.ComposeMeshMaterials(meshMaterials, [new WorldSurfaceMaterial()]));
        Assert.Same(
            meshMaterials,
            WorldScene.ComposeMeshMaterials(meshMaterials, [new WorldSurfaceMaterial { TextureId = defaultTextureId }]));
    }

    [Fact]
    public void ApplyingGeometryWithDefaultTextureEntryKeepsTheMeshMaterialList()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        IReadOnlyList<WorldSurfaceMaterial> meshMaterials =
        [
            new WorldSurfaceMaterial
            {
                TextureId = Guid.NewGuid(),
                NormalTextureId = Guid.NewGuid(),
            },
        ];
        var geometry = new WorldObjectMesh(
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
            [0, 1, 2])
        {
            Materials = meshMaterials,
        };

        scene.AddOrUpdate(CreateObject(id, Vector3.Zero) with
        {
            GeometryAssetId = assetId,
            GeometryType = 5,
            FaceMaterials = [new WorldSurfaceMaterial()],
        });

        Assert.True(scene.ApplyGeometry(id, assetId, geometry, 2));
        var applied = Assert.Single(scene.Capture().Objects);
        Assert.Same(meshMaterials, applied.FaceMaterials);
    }

    [Fact]
    public void ClassicMeshAppliesMirrorAndInvertSculptFlags()
    {
        var geometry = new WorldObjectMesh(
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
            [0, 1, 2]);
        var baseObject = CreateObject(Guid.NewGuid(), Vector3.Zero) with { Geometry = geometry };

        var plainScene = new WorldScene();
        plainScene.AddOrUpdate(baseObject);
        var plain = WorldMeshBuilder.Build(plainScene.Capture(), Vector3.Zero, 10);

        var mirrorScene = new WorldScene();
        mirrorScene.AddOrUpdate(baseObject with { Id = Guid.NewGuid(), SculptType = 0x80 });
        var mirror = WorldMeshBuilder.Build(mirrorScene.Capture(), Vector3.Zero, 10);

        Assert.Equal(-plain.Vertices[1].Position.X, mirror.Vertices[1].Position.X, 4);
        Assert.Equal(new[] { plain.Indices[0], plain.Indices[2], plain.Indices[1] }, mirror.Indices);

        var invertScene = new WorldScene();
        invertScene.AddOrUpdate(baseObject with { Id = Guid.NewGuid(), SculptType = 0x40 });
        var invert = WorldMeshBuilder.Build(invertScene.Capture(), Vector3.Zero, 10);

        Assert.Equal(plain.Vertices[1].Position, invert.Vertices[1].Position);
        Assert.Equal(-plain.Vertices[1].Normal.Y, invert.Vertices[1].Normal.Y, 4);
        Assert.Equal(new[] { plain.Indices[0], plain.Indices[2], plain.Indices[1] }, invert.Indices);

        var bothScene = new WorldScene();
        bothScene.AddOrUpdate(baseObject with { Id = Guid.NewGuid(), SculptType = 0xC0 });
        var both = WorldMeshBuilder.Build(bothScene.Capture(), Vector3.Zero, 10);

        Assert.Equal(plain.Indices, both.Indices);
    }

    [Fact]
    public void DistantPrimsUseReducedVolumeTessellation()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        scene.AddOrUpdate(CreateObject(id, Vector3.Zero) with { Shape = WorldPrimitiveShape.Cylinder });

        var near = WorldMeshBuilder.Build(scene.Capture(), new Vector3(0, 0, 5), 1000);
        var far = WorldMeshBuilder.Build(scene.Capture(), new Vector3(0, 0, 500), 1000);

        Assert.True(far.Indices.Length < near.Indices.Length);
        Assert.All(far.Vertices, vertex => Assert.True(IsFinite(vertex.Position)));
    }

    [Fact]
    public void MeshLodHysteresisPreventsFlappingAtThresholds()
    {
        var id = Guid.NewGuid();
        var mesh = CreateObject(id, Vector3.Zero) with
        {
            GeometryAssetId = Guid.NewGuid(),
            GeometryLod = 2,
        };

        // Official calcLOD tangents for radius 0.866: 3 m -> 0.31, 3.5 m -> 0.26, 4.2 m -> 0.22,
        // 4.4 m -> 0.21, 20 m -> 0.05, 25 m -> 0.04, 28 m -> 0.03, 40 m -> 0.02.
        // Up at the official boundary, however little it is crossed: only the way down has a margin.
        Assert.Equal(3, WorldMeshBuilder.SelectMeshLod(mesh, new Vector3(0, 0, 3f)));
        Assert.Equal(3, WorldMeshBuilder.SelectMeshLod(mesh, new Vector3(0, 0, 3.5f)));

        var high = mesh with { GeometryLod = 3 };
        // 4.2 m is below the boundary but not below the 10% margin.
        Assert.Equal(3, WorldMeshBuilder.SelectMeshLod(high, new Vector3(0, 0, 4.2f)));
        // 4.4 m falls far enough to step down.
        Assert.Equal(2, WorldMeshBuilder.SelectMeshLod(high, new Vector3(0, 0, 4.4f)));

        Assert.Equal(1, WorldMeshBuilder.SelectMeshLod(mesh, new Vector3(0, 0, 20f)));
        var low = mesh with { GeometryLod = 1 };
        Assert.Equal(1, WorldMeshBuilder.SelectMeshLod(low, new Vector3(0, 0, 25f)));
        Assert.Equal(1, WorldMeshBuilder.SelectMeshLod(low, new Vector3(0, 0, 28f)));
        Assert.Equal(0, WorldMeshBuilder.SelectMeshLod(low, new Vector3(0, 0, 40f)));

        // Volume prims carry no mesh LOD, so they keep the plain thresholds.
        Assert.Equal(3, WorldMeshBuilder.SelectMeshLod(CreateObject(id, Vector3.Zero), new Vector3(0, 0, 3.5f)));
    }

    [Fact]
    public void VolumeLodBiasScalesPrimDetail()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        scene.AddOrUpdate(CreateObject(id, Vector3.Zero) with { Shape = WorldPrimitiveShape.Cylinder });
        var worldObject = Assert.Single(scene.Capture().Objects, item => item.Id == id);
        var camera = new Vector3(0, 0, 8);

        Assert.Equal(2.5f, WorldMeshBuilder.SelectPrimDetail(worldObject, camera));
        Assert.Equal(4f, WorldMeshBuilder.SelectPrimDetail(worldObject, camera, 2f));
        // LLVOVolume::calcLOD: a cylinder's radius is |(0.6, 0.6, 0) * scale| = 0.85; the distance is
        // scaled by 1 - 0.1 * factor and PI/3. At 0.5x the tangent is round(0.5 * 0.85 / 7.96) = 0.05,
        // LOD 1.
        Assert.Equal(1.5f, WorldMeshBuilder.SelectPrimDetail(worldObject, camera, 0.5f));

        Assert.Equal(3f, WorldMeshBuilder.SelectSculptDetail(worldObject, camera));
        Assert.Equal(4f, WorldMeshBuilder.SelectSculptDetail(worldObject, camera, 2f));
        Assert.Equal(0, WorldMeshBuilder.SelectVolumeLod(worldObject, new Vector3(0, 0, 500), 1f));
    }

    [Fact]
    public void PrimDetailFollowsTheViewerLodScales()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        scene.AddOrUpdate(CreateObject(id, Vector3.Zero) with { Shape = WorldPrimitiveShape.Cylinder });
        var snapshot = scene.Capture();
        var worldObject = Assert.Single(snapshot.Objects, item => item.Id == id);

        // LLVOVolume::calcLOD with a cylinder radius |(0.6, 0.6, 0) * scale| = 0.85:
        // 2 m -> tan 0.5 (LOD 3), 10 m -> 0.09 (LOD 2), 20 m -> 0.05 (LOD 1), 40 m -> 0.02 (LOD 0).
        Assert.Equal(4f, WorldMeshBuilder.SelectPrimDetail(worldObject, new Vector3(0, 0, 2)));
        Assert.Equal(2.5f, WorldMeshBuilder.SelectPrimDetail(worldObject, new Vector3(0, 0, 10)));
        Assert.Equal(1.5f, WorldMeshBuilder.SelectPrimDetail(worldObject, new Vector3(0, 0, 20)));
        Assert.Equal(1f, WorldMeshBuilder.SelectPrimDetail(worldObject, new Vector3(0, 0, 40)));

        // Each LOD step removes profile and path segments, so a nearer build cannot be cheaper.
        var near = WorldMeshBuilder.Build(snapshot, new Vector3(0, 0, 2), 1000);
        var medium = WorldMeshBuilder.Build(snapshot, new Vector3(0, 0, 10), 1000);
        var far = WorldMeshBuilder.Build(snapshot, new Vector3(0, 0, 40), 1000);
        Assert.True(near.Indices.Length > medium.Indices.Length);
        Assert.True(medium.Indices.Length > far.Indices.Length);
    }

    [Fact]
    public void AvatarFallbackBuildsRecognizableLowPolyGeometry()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            Shape = WorldPrimitiveShape.Avatar,
            Scale = new Vector3(0.6f, 0.6f, 1.8f),
        });

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        Assert.Equal(4032, mesh.Indices.Length);
        Assert.True(mesh.Vertices.Max(vertex => vertex.Position.Y) > 1.3f);
        Assert.All(mesh.Vertices, vertex => Assert.True(IsFinite(vertex.Position)));
    }

    [Fact]
    public void AvatarForestCaptureFollowsTheIncrementalParentIndex()
    {
        var scene = new WorldScene();
        var avatarId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var unrelatedId = Guid.NewGuid();
        scene.AddOrUpdate(CreateObject(avatarId, Vector3.Zero) with
        {
            Shape = WorldPrimitiveShape.Avatar,
            LocalId = 10,
        });
        scene.AddOrUpdate(CreateObject(attachmentId, new Vector3(0, 0, 1)) with
        {
            LocalId = 11,
            ParentLocalId = 10,
            AttachmentPoint = 1,
        });
        scene.AddOrUpdate(CreateObject(childId, new Vector3(0, 0, 2)) with
        {
            LocalId = 12,
            ParentLocalId = 11,
        });
        scene.AddOrUpdate(CreateObject(unrelatedId, new Vector3(5, 0, 0)) with { LocalId = 20 });

        var forest = new List<WorldSceneObject>();
        scene.CaptureAvatarForest(forest);
        Assert.Equal(3, forest.Count);
        Assert.Contains(forest, item => item.Id == avatarId);
        Assert.Contains(forest, item => item.Id == attachmentId);
        Assert.Contains(forest, item => item.Id == childId);
        Assert.DoesNotContain(forest, item => item.Id == unrelatedId);

        // Reparenting the attachment out of the avatar removes its whole subtree from the forest.
        scene.AddOrUpdate(CreateObject(attachmentId, new Vector3(0, 0, 1)) with
        {
            LocalId = 11,
            ParentLocalId = 0,
            AttachmentPoint = 1,
        });
        scene.CaptureAvatarForest(forest);
        Assert.Equal(avatarId, Assert.Single(forest).Id);

        // Removing the avatar leaves no roots to walk from.
        scene.Remove(avatarId);
        scene.CaptureAvatarForest(forest);
        Assert.Empty(forest);
    }

    [Fact]
    public void AvatarRootCaptureMatchesTheForestAvatarsWithoutAttachments()
    {
        var scene = new WorldScene();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        scene.AddOrUpdate(CreateObject(first, Vector3.Zero) with { Shape = WorldPrimitiveShape.Avatar, LocalId = 10 });
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.One) with { LocalId = 11, ParentLocalId = 10, AttachmentPoint = 1 });
        scene.AddOrUpdate(CreateObject(second, new Vector3(3, 0, 0)) with { Shape = WorldPrimitiveShape.Avatar, LocalId = 20 });
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(9, 0, 0)) with { LocalId = 30 });

        var forest = new List<WorldSceneObject>();
        var roots = new List<WorldSceneObject> { CreateObject(Guid.NewGuid(), Vector3.Zero) };
        scene.CaptureAvatarForest(forest);
        scene.CaptureAvatarRoots(roots);

        Assert.Equal(
            forest.Where(item => item.Shape == WorldPrimitiveShape.Avatar).Select(item => item.Id),
            roots.Select(item => item.Id));
        Assert.Equal(2, roots.Count);

        // The captured record is the current one, so per-frame consumers see fresh positions.
        scene.AddOrUpdate(CreateObject(second, new Vector3(4, 0, 0)) with { Shape = WorldPrimitiveShape.Avatar, LocalId = 20 });
        scene.CaptureAvatarRoots(roots);
        Assert.Equal(new Vector3(4, 0, 0), roots.Single(item => item.Id == second).Position);
    }

    [Fact]
    public void AForestListTakesFreshAvatarsUntilSomebodyComesOrLeaves()
    {
        var scene = new WorldScene();
        var avatarId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        var avatar = CreateObject(avatarId, Vector3.Zero) with { Shape = WorldPrimitiveShape.Avatar, LocalId = 10 };
        scene.AddOrUpdate(avatar);
        scene.AddOrUpdate(CreateObject(attachmentId, Vector3.UnitZ) with { LocalId = 11, ParentLocalId = 10, AttachmentPoint = 1 });
        var forest = new List<WorldSceneObject>();
        var avatars = new List<int>();
        var generation = scene.CaptureAvatarForest(forest, avatars);

        scene.AddOrUpdate(avatar with { Position = new Vector3(4, 0, 0) });
        Assert.True(scene.TryRefreshForestAvatars(forest, avatars, generation));
        Assert.Equal(new Vector3(4, 0, 0), forest.Single(item => item.Id == avatarId).Position);
        Assert.Contains(forest, item => item.Id == attachmentId);

        scene.AddOrUpdate(CreateObject(otherId, Vector3.One) with { Shape = WorldPrimitiveShape.Avatar, LocalId = 20 });
        Assert.False(scene.TryRefreshForestAvatars(forest, avatars, generation));
        generation = scene.CaptureAvatarForest(forest, avatars);
        Assert.Equal(new HashSet<Guid> { avatarId, otherId }, avatars.Select(index => forest[index].Id).ToHashSet());
        Assert.True(scene.TryRefreshForestAvatars(forest, avatars, generation));
        scene.Remove(otherId);
        Assert.False(scene.TryRefreshForestAvatars(forest, avatars, generation));
        Assert.False(scene.TryRefreshForestAvatars(forest, avatars, generation - 1));
    }

    [Fact]
    public void PublishedAttachmentTransformsAreKeptUntilTheNextOnes()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var none = new Dictionary<Guid, Matrix4x4>();
        var first = new Dictionary<Guid, Matrix4x4> { [id] = Matrix4x4.CreateTranslation(1, 0, 0) };
        var second = new Dictionary<Guid, Matrix4x4> { [id] = Matrix4x4.CreateTranslation(2, 0, 0) };
        scene.PublishAvatarAttachmentTransforms(first, second, changed: true);
        Assert.Equal(first[id], scene.CaptureAvatarAttachmentTransforms()[id]);
        Assert.Equal(second[id], scene.CaptureAvatarAttachmentLocalTransforms()[id]);

        scene.PublishAvatarAttachmentTransforms(second, none, changed: false);
        first.Clear();
        Assert.Equal(second[id], scene.CaptureAvatarAttachmentTransforms()[id]);
        Assert.Empty(scene.CaptureAvatarAttachmentLocalTransforms());

        // Given to be copied, and a scene that is emptied does not empty what was published
        scene.SetAvatarAttachmentTransforms(first, first);
        Assert.Empty(scene.CaptureAvatarAttachmentTransforms());
        scene.PublishAvatarAttachmentTransforms(second, second, changed: true);
        scene.Clear();
        Assert.Single(second);
    }

    [Fact]
    public void AForestCaptureTellsWhetherAnythingWornChanged()
    {
        var scene = new WorldScene();
        var avatar = CreateObject(Guid.NewGuid(), Vector3.Zero) with { Shape = WorldPrimitiveShape.Avatar, LocalId = 10 };
        var hat = CreateObject(Guid.NewGuid(), Vector3.UnitZ) with { LocalId = 11, ParentLocalId = 10, AttachmentPoint = 1 };
        var shoe = CreateObject(Guid.NewGuid(), Vector3.UnitX) with { LocalId = 12, ParentLocalId = 10, AttachmentPoint = 7 };
        scene.AddOrUpdate(avatar);
        scene.AddOrUpdate(hat);
        scene.AddOrUpdate(shoe);
        var forest = new List<WorldSceneObject>();
        var avatars = new List<int>();
        Assert.True(Capture());
        Assert.False(Capture());

        scene.AddOrUpdate(avatar with { Position = new Vector3(4, 0, 0) });
        Assert.False(Capture());
        Assert.Equal(new Vector3(4, 0, 0), forest[avatars.Single()].Position);

        scene.AddOrUpdate(hat with { Color = Vector4.Zero });
        Assert.True(Capture());
        scene.Remove(shoe.Id);
        Assert.True(Capture());
        Assert.Equal(2, forest.Count);
        Assert.False(Capture());

        bool Capture()
        {
            scene.CaptureAvatarForest(forest, avatars, out var changed);
            return changed;
        }
    }

    [Fact]
    public void ReplaceObjectsRebuildsTheAvatarForestIndex()
    {
        var scene = new WorldScene();
        var avatarId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        scene.ReplaceObjects(
        [
            CreateObject(avatarId, Vector3.Zero) with { Shape = WorldPrimitiveShape.Avatar, LocalId = 10 },
            CreateObject(attachmentId, new Vector3(0, 0, 1)) with { LocalId = 11, ParentLocalId = 10, AttachmentPoint = 1 },
        ]);

        var forest = new List<WorldSceneObject>();
        scene.CaptureAvatarForest(forest);
        Assert.Equal(2, forest.Count);

        scene.Clear();
        scene.CaptureAvatarForest(forest);
        Assert.Empty(forest);
    }

    [Fact]
    public void AvatarShapeChangesUpdateTheForestRoots()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var forest = new List<WorldSceneObject>();
        scene.AddOrUpdate(CreateObject(id, Vector3.Zero) with { LocalId = 10 });
        scene.CaptureAvatarForest(forest);
        Assert.Empty(forest);

        scene.AddOrUpdate(CreateObject(id, Vector3.Zero) with
        {
            LocalId = 10,
            Shape = WorldPrimitiveShape.Avatar,
        });
        scene.CaptureAvatarForest(forest);
        Assert.Equal(id, Assert.Single(forest).Id);

        scene.AddOrUpdate(CreateObject(id, Vector3.Zero) with { LocalId = 10 });
        scene.CaptureAvatarForest(forest);
        Assert.Empty(forest);
    }

    [Fact]
    public void MovingALinksetRootMovesItsChildPrimsWithIt()
    {
        var scene = new WorldScene();
        var rootId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var root = CreateObject(rootId, new Vector3(10, 10, 10)) with { LocalId = 60 };
        var child = CreateObject(childId, new Vector3(0.5f, 0, 0)) with
        {
            LocalId = 61,
            ParentLocalId = 60,
        };
        // A nested descendant (e.g. a seated avatar's attachment chain or nested link) and an unrelated prim.
        var grandchildId = Guid.NewGuid();
        var grandchild = CreateObject(grandchildId, new Vector3(0, 0.5f, 0)) with { LocalId = 62, ParentLocalId = 61 };
        var otherId = Guid.NewGuid();
        var other = CreateObject(otherId, new Vector3(30, 30, 10)) with { LocalId = 70 };
        scene.AddOrUpdate(root);
        scene.AddOrUpdate(child);
        scene.AddOrUpdate(grandchild);
        scene.AddOrUpdate(other);

        scene.AddOrUpdate(root with { Position = new Vector3(12, 10, 10) });

        var snapshot = scene.Capture();
        Assert.True(Assert.Single(snapshot.Objects, worldObject => worldObject.Id == rootId).IsMoving);
        Assert.True(Assert.Single(snapshot.Objects, worldObject => worldObject.Id == childId).IsMoving);
        Assert.True(Assert.Single(snapshot.Objects, worldObject => worldObject.Id == grandchildId).IsMoving);
        Assert.False(Assert.Single(snapshot.Objects, worldObject => worldObject.Id == otherId).IsMoving);
        Assert.True(scene.HasMovingObjects);

        var revision = snapshot.Revision;
        scene.AddOrUpdate(root with { Position = new Vector3(14, 10, 10) });
        Assert.Equal(revision, scene.Capture().Revision);
    }

    [Fact]
    public void PrimMotionJoinsTheDynamicPathWithoutRebuildingTheRegion()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var original = CreateObject(id, new Vector3(1, 2, 3));
        scene.AddOrUpdate(original);
        var afterAdd = scene.Capture();

        scene.AddOrUpdate(original with { Position = new Vector3(4, 5, 6) });
        var afterTransition = scene.Capture();
        var moving = Assert.Single(afterTransition.Objects);

        Assert.True(moving.IsMoving);
        Assert.True(scene.HasMovingObjects);
        Assert.True(afterTransition.Revision > afterAdd.Revision);

        scene.AddOrUpdate(original with { Position = new Vector3(7, 8, 9) });
        var afterSecondMotion = scene.Capture();

        Assert.Equal(afterTransition.Revision, afterSecondMotion.Revision);
        Assert.True(Assert.Single(afterSecondMotion.Objects).IsMoving);

        scene.AddOrUpdate(original with
        {
            Position = new Vector3(7, 8, 9),
            Color = new Vector4(1, 0, 0, 1),
        });
        Assert.True(scene.Capture().Revision > afterSecondMotion.Revision);
    }

    [Fact]
    public void AvatarAncestorWalkFindsWornLinksets()
    {
        var scene = new WorldScene();
        var avatarId = Guid.NewGuid();
        var avatar = CreateObject(avatarId, Vector3.Zero) with
        {
            LocalId = 50,
            Shape = WorldPrimitiveShape.Avatar,
        };
        var root = CreateObject(Guid.NewGuid(), new Vector3(1, 0, 0)) with
        {
            LocalId = 51,
            ParentLocalId = 50,
        };
        var child = CreateObject(Guid.NewGuid(), new Vector3(0, 0, 1)) with
        {
            LocalId = 52,
            ParentLocalId = 51,
        };
        var other = CreateObject(Guid.NewGuid(), new Vector3(5, 5, 0)) with { LocalId = 60 };
        scene.AddOrUpdate(avatar);
        scene.AddOrUpdate(root);
        scene.AddOrUpdate(child);
        scene.AddOrUpdate(other);

        Assert.True(scene.HasAvatarAncestor(avatarId, avatarId));
        Assert.True(scene.HasAvatarAncestor(root.Id, avatarId));
        Assert.True(scene.HasAvatarAncestor(child.Id, avatarId));
        Assert.False(scene.HasAvatarAncestor(other.Id, avatarId));
        Assert.False(scene.HasAvatarAncestor(Guid.NewGuid(), avatarId));
        Assert.False(scene.HasAvatarAncestor(child.Id, Guid.Empty));

        scene.Remove(root.Id);
        Assert.False(scene.HasAvatarAncestor(child.Id, avatarId));
    }

    [Fact]
    public void IsHudObjectFollowsTheLinksetToAHudAttachmentPoint()
    {
        // The HUD-only World view loads assets only for prims of linksets worn on HUD points 31-38.
        var scene = new WorldScene();
        var avatar = CreateObject(Guid.NewGuid(), Vector3.Zero) with { LocalId = 70, Shape = WorldPrimitiveShape.Avatar };
        var hudRoot = CreateObject(Guid.NewGuid(), Vector3.Zero) with { LocalId = 71, ParentLocalId = 70, AttachmentPoint = 33 };
        var hudChild = CreateObject(Guid.NewGuid(), Vector3.Zero) with { LocalId = 72, ParentLocalId = 71 };
        var wornRoot = CreateObject(Guid.NewGuid(), Vector3.Zero) with { LocalId = 73, ParentLocalId = 70, AttachmentPoint = 2 };
        var orphan = CreateObject(Guid.NewGuid(), Vector3.Zero) with { LocalId = 75, ParentLocalId = 74 };
        var ground = CreateObject(Guid.NewGuid(), new Vector3(5, 5, 0)) with { LocalId = 80 };
        foreach (var worldObject in new[] { avatar, hudRoot, hudChild, wornRoot, orphan, ground })
        {
            scene.AddOrUpdate(worldObject);
        }

        Assert.True(scene.IsHudObject(hudRoot.Id));
        Assert.True(scene.IsHudObject(hudChild.Id));
        Assert.False(scene.IsHudObject(wornRoot.Id));
        Assert.False(scene.IsHudObject(avatar.Id));
        Assert.False(scene.IsHudObject(ground.Id));
        // A child that arrived before its root is not known to be a HUD yet (the deferred sweep catches it later).
        Assert.False(scene.IsHudObject(orphan.Id));
        Assert.False(scene.IsHudObject(Guid.NewGuid()));
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with { LocalId = 74, ParentLocalId = 70, AttachmentPoint = 38 });
        Assert.True(scene.IsHudObject(orphan.Id));
    }

    [Fact]
    public void NeighbourRegionPositionsGetTheirOwnStaticCells()
    {
        // Objects of neighbouring regions sit below 0 or above 256 in region space. Clamped into the region's
        // edge cells they made one cell hold most of a border scene, which nothing could cull.
        var edge = WorldScene.StaticCellIndex(new Vector3(250, 250, 20));
        var east = WorldScene.StaticCellIndex(new Vector3(300, 250, 20));
        var northEast = WorldScene.StaticCellIndex(new Vector3(300, 300, 20));
        var west = WorldScene.StaticCellIndex(new Vector3(-10, 250, 20));
        Assert.Equal(4, new[] { edge, east, northEast, west }.Distinct().Count());

        Assert.Equal(new Vector2(240, 240), WorldScene.StaticCellCenter(edge));
        Assert.Equal(new Vector2(304, 240), WorldScene.StaticCellCenter(east));
        Assert.Equal(new Vector2(-16, 240), WorldScene.StaticCellCenter(west));

        // Further than one region out, positions share the outer ring; nothing indexes outside the grid.
        Assert.Equal(
            WorldScene.StaticCellIndex(new Vector3(600, 10, 0)),
            WorldScene.StaticCellIndex(new Vector3(9000, 10, 0)));
        Assert.InRange(WorldScene.StaticCellIndex(new Vector3(-9000, -9000, 0)), 0, WorldScene.StaticCellCount - 1);
        Assert.InRange(WorldScene.StaticCellIndex(new Vector3(9000, 9000, 0)), 0, WorldScene.StaticCellCount - 1);
    }

    [Fact]
    public void UpdatingAPrimMarksOnlyItsStaticCell()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var original = CreateObject(id, new Vector3(10, 10, 0)) with { LocalId = 10 };
        scene.AddOrUpdate(original);
        var before = scene.Capture();

        scene.AddOrUpdate(original with { Color = new Vector4(1, 0, 0, 1) });
        var after = scene.Capture();

        var cell = WorldScene.StaticCellIndex(new Vector3(10, 10, 0));
        Assert.Equal(WorldScene.StaticCellCount, after.StaticCellSerials.Count);
        Assert.NotEqual(before.StaticCellSerials[cell], after.StaticCellSerials[cell]);
        Assert.Equal(before.StaticCellEpoch, after.StaticCellEpoch);
        for (var index = 0; index < before.StaticCellSerials.Count; index++)
        {
            if (index != cell)
            {
                Assert.Equal(before.StaticCellSerials[index], after.StaticCellSerials[index]);
            }
        }
    }

    [Fact]
    public void LinkedChildUpdatesInvalidateOnlyTheResolvedCells()
    {
        var scene = new WorldScene();
        var root = CreateObject(Guid.NewGuid(), new Vector3(10, 10, 0)) with { LocalId = 20 };
        var child = CreateObject(Guid.NewGuid(), new Vector3(0, 0, 1)) with
        {
            LocalId = 21,
            ParentLocalId = 20,
        };
        scene.AddOrUpdate(root);
        scene.AddOrUpdate(child);
        var before = scene.Capture();

        scene.AddOrUpdate(child with { Color = new Vector4(0, 1, 0, 1) });
        var after = scene.Capture();

        // The child's resolved world origin (10, 10) lies in the same cell as its root, so only that
        // cell is marked instead of clearing the whole grid.
        Assert.Equal(before.StaticCellEpoch, after.StaticCellEpoch);
        Assert.NotEqual(before.StaticCellSerials[StaticCellTestHelper.RegionCell(0)], after.StaticCellSerials[StaticCellTestHelper.RegionCell(0)]);
    }

    [Fact]
    public void AnObjectSetDownElsewhereInvalidatesOnlyTheCellsItAndItsChildrenLeaveAndEnter()
    {
        // Moved and recoloured in one update (moved alone it joins the moving prims): every cell of the world was built again.
        var scene = new WorldScene();
        var root = CreateObject(Guid.NewGuid(), new Vector3(10, 10, 0)) with { LocalId = 20 };
        var child = CreateObject(Guid.NewGuid(), new Vector3(40, 0, 0)) with { LocalId = 21, ParentLocalId = 20 };
        scene.AddOrUpdate(root);
        scene.AddOrUpdate(child);
        var before = scene.Capture();

        // A quarter turn swings the child from (50, 10) to (10, 50); the root stays in its cell.
        var turned = root with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f), Color = new Vector4(0, 1, 0, 1) };
        scene.AddOrUpdate(turned);
        var after = scene.Capture();
        Assert.Equal(before.StaticCellEpoch, after.StaticCellEpoch);
        Assert.Equal(new[] { 0, 1, 8 }.Select(StaticCellTestHelper.RegionCell).Order(), ChangedCells(before, after));

        // (10, 10) to (100, 10), and the child from (10, 50) to (100, 50)
        scene.AddOrUpdate(turned with { Position = new Vector3(100, 10, 0), Color = Vector4.One });
        var moved = scene.Capture();
        Assert.Equal(before.StaticCellEpoch, moved.StaticCellEpoch);
        Assert.Equal(new[] { 0, 3, 8, 11 }.Select(StaticCellTestHelper.RegionCell).Order(), ChangedCells(after, moved));

        static IEnumerable<int> ChangedCells(WorldSceneSnapshot first, WorldSceneSnapshot second) =>
            Enumerable.Range(0, WorldScene.StaticCellCount).Where(cell => first.StaticCellSerials[cell] != second.StaticCellSerials[cell]);
    }

    [Fact]
    public void TheSkylineIsMeasuredFromTheMiddleOfA48MetreCube()
    {
        var centre = WorldSkyline.BuildCentre(new Vector3(100, 10, 25));
        Assert.Equal(new Vector3(120, 24, 24), centre);
        Assert.Equal(centre, WorldSkyline.BuildCentre(new Vector3(143, 47, 1)));
        Assert.NotEqual(centre, WorldSkyline.BuildCentre(new Vector3(145, 47, 1)));
        Assert.Equal(-24f, WorldSkyline.BuildCentre(new Vector3(-1, 0, 0)).X);
    }

    [Fact]
    public void RemovingAParentInvalidatesOnlyTheChildrensResolvedCells()
    {
        var scene = new WorldScene();
        var rootId = Guid.NewGuid();
        const uint rootLocalId = 20;
        scene.AddOrUpdate(new WorldSceneObject(
            rootId,
            rootLocalId,
            0,
            new Vector3(100, 100, 0),
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One));
        scene.AddOrUpdate(new WorldSceneObject(
            Guid.NewGuid(),
            21,
            rootLocalId,
            new Vector3(40, 10, 0),
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One));
        var before = scene.Capture();

        scene.Remove(rootId);
        var after = scene.Capture();

        Assert.Equal(before.StaticCellEpoch, after.StaticCellEpoch);
        // (140, 110) was the resolved child cell. Once the root is gone the child is a hidden orphan,
        // so its linkset-local fallback (40, 10) gains no geometry and is left alone.
        Assert.NotEqual(before.StaticCellSerials[StaticCellTestHelper.RegionCell(28)], after.StaticCellSerials[StaticCellTestHelper.RegionCell(28)]);
        Assert.Equal(before.StaticCellSerials[StaticCellTestHelper.RegionCell(1)], after.StaticCellSerials[StaticCellTestHelper.RegionCell(1)]);
    }

    [Fact]
    public void ReplacingObjectsInvalidatesEveryStaticCell()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        scene.AddOrUpdate(CreateObject(id, new Vector3(10, 10, 0)));
        var before = scene.Capture();

        scene.ReplaceObjects([CreateObject(id, new Vector3(10, 10, 0))]);
        var after = scene.Capture();

        Assert.True(after.StaticCellEpoch > before.StaticCellEpoch);
    }

    [Fact]
    public void ContinuedMotionDoesNotInvalidateStaticCells()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var original = CreateObject(id, new Vector3(40, 40, 0));
        scene.AddOrUpdate(original);
        scene.AddOrUpdate(original with { Position = new Vector3(42, 40, 0) });
        var afterTransition = scene.Capture();

        scene.AddOrUpdate(original with { Position = new Vector3(44, 40, 0) });
        var afterMotion = scene.Capture();

        Assert.Equal(afterTransition.StaticCellSerials, afterMotion.StaticCellSerials);
        Assert.Equal(afterTransition.StaticCellEpoch, afterMotion.StaticCellEpoch);
    }

    [Fact]
    public void MovingPrimsMoveToTheDynamicBuildOnceTheStaticMeshDropsThem()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var original = CreateObject(id, new Vector3(1, 2, 3));
        scene.AddOrUpdate(original);
        scene.AddOrUpdate(original with { Position = new Vector3(4, 5, 6) });
        var snapshot = scene.Capture();
        var moving = Assert.Single(snapshot.Objects);

        var staticMesh = WorldMeshBuilder.Build(
            snapshot,
            Vector3.Zero,
            64,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static);
        var dynamicTooEarly = WorldMeshBuilder.Build(
            snapshot,
            Vector3.Zero,
            64,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Flexible,
            publishedStaticRevision: moving.MovingSinceRevision - 1);
        var dynamicReady = WorldMeshBuilder.Build(
            snapshot,
            Vector3.Zero,
            64,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Flexible,
            publishedStaticRevision: moving.MovingSinceRevision);

        Assert.DoesNotContain(staticMesh.Vertices, vertex => vertex.ObjectId == id);
        Assert.DoesNotContain(dynamicTooEarly.Vertices, vertex => vertex.ObjectId == id);
        Assert.Contains(dynamicReady.Vertices, vertex => vertex.ObjectId == id);
    }

    [Fact]
    public void DynamicBuildReusesRetiredVertexAndIndexArraysWhenTopologyMatches()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var original = CreateObject(id, new Vector3(1, 2, 3));
        scene.AddOrUpdate(original);
        scene.AddOrUpdate(original with { Position = new Vector3(4, 5, 6) });
        var snapshot = scene.Capture();
        var moving = Assert.Single(snapshot.Objects);

        WorldMesh Build(WorldVertex[]? vertices = null, uint[]? indices = null)
        {
            return WorldMeshBuilder.Build(
                snapshot,
                Vector3.Zero,
                64,
                includeAvatars: false,
                geometryFilter: WorldGeometryFilter.Flexible,
                publishedStaticRevision: moving.MovingSinceRevision,
                reuseVertices: vertices,
                reuseIndices: indices);
        }

        var first = Build();
        Assert.NotEmpty(first.Vertices);
        Assert.NotEmpty(first.Indices);

        var second = Build(first.Vertices, first.Indices);
        Assert.Same(first.Vertices, second.Vertices);
        Assert.Same(first.Indices, second.Indices);
        Assert.Equal(first.Indices, second.Indices);
        Assert.Equal(first.Vertices.Length, second.Vertices.Length);

        var third = Build(Array.Empty<WorldVertex>(), Array.Empty<uint>());
        Assert.NotSame(first.Vertices, third.Vertices);
        Assert.Equal(first.Vertices.Length, third.Vertices.Length);
        Assert.Equal(first.Indices, third.Indices);
    }

    [Fact]
    public void TransformQuietMovingPrimsBakeIntoMergedWorldSpaceBatches()
    {
        var scene = new WorldScene();
        var quietSince = System.Diagnostics.Stopwatch.GetTimestamp() - System.Diagnostics.Stopwatch.Frequency * 60;
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var first = CreateObject(firstId, new Vector3(10, 10, 20)) with
        {
            LocalId = 60,
            IsMoving = true,
            MovingSinceRevision = 0,
            MotionTimestamp = quietSince,
        };
        scene.AddOrUpdate(first);
        scene.AddOrUpdate(first with { Id = secondId, LocalId = 61, Position = new Vector3(12, 10, 20) });
        var camera = new Vector3(11, 10, 20);

        var dormantMesh = WorldMeshBuilder.Build(
            scene.Capture(),
            camera,
            64,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Flexible,
            publishedStaticRevision: 0);

        // Both prims are transform-quiet, so their world transforms are baked and the shared material
        // merges them into one world-space batch instead of two per-object model draws.
        Assert.Contains(dormantMesh.Vertices, vertex => vertex.ObjectId == firstId);
        Assert.Contains(dormantMesh.Vertices, vertex => vertex.ObjectId == secondId);
        Assert.DoesNotContain(dormantMesh.Batches, batch => batch.ModelObjectId != Guid.Empty);

        // A fresh transform keeps that prim on the per-object model path; its quiet sibling stays baked.
        scene.AddOrUpdate(first with
        {
            Position = new Vector3(10.5f, 10, 20),
            MotionTimestamp = System.Diagnostics.Stopwatch.GetTimestamp(),
        });
        var activeMesh = WorldMeshBuilder.Build(
            scene.Capture(),
            camera,
            64,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Flexible,
            publishedStaticRevision: 0);

        Assert.Contains(activeMesh.Batches, batch => batch.ModelObjectId == firstId);
        Assert.DoesNotContain(activeMesh.Batches, batch => batch.ModelObjectId == secondId);
    }

    [Fact]
    public void ReplacingAForeignSceneNormalizesMovingPrimRevisions()
    {
        // The source scene's revision timeline is unrelated to the destination's; a moving revision carried
        // across must not keep the prim out of the destination's dynamic build.
        var source = new WorldScene();
        for (var index = 0; index < 20; index++)
        {
            source.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(index, 0, 0)) with { LocalId = (uint)(index + 1) });
        }

        var id = Guid.NewGuid();
        var movingObject = CreateObject(id, new Vector3(10, 0, 0)) with { LocalId = 500 };
        source.AddOrUpdate(movingObject);
        source.AddOrUpdate(movingObject with { Position = new Vector3(12, 0, 0) });

        var destination = new WorldScene();
        destination.ReplaceObjects(source.Capture().Objects);
        var snapshot = destination.Capture();
        var replaced = Assert.Single(snapshot.Objects, worldObject => worldObject.Id == id);

        Assert.True(replaced.IsMoving);
        Assert.Equal(0, replaced.MovingSinceRevision);
        Assert.True(destination.HasMovingObjects);

        var dynamicMesh = WorldMeshBuilder.Build(
            snapshot,
            new Vector3(12, 0, 0),
            64,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Flexible,
            publishedStaticRevision: snapshot.Revision);

        Assert.Contains(dynamicMesh.Vertices, vertex => vertex.ObjectId == id);
    }

    [Fact]
    public void LinkedChildrenArePlacedBelowTheirAttachmentRootInOnePassOrOutOfOrder()
    {
        // A worn linkset three deep, an object whose parent is unknown and one below a root that was never placed.
        var root = CreateObject(Guid.NewGuid(), new Vector3(1, 0, 0)) with { LocalId = 10, ParentLocalId = 1 };
        var child = CreateObject(Guid.NewGuid(), new Vector3(0, 2, 0)) with
        {
            LocalId = 11,
            ParentLocalId = 10,
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f),
        };
        var grandchild = CreateObject(Guid.NewGuid(), new Vector3(0, 0, 3)) with { LocalId = 12, ParentLocalId = 11 };
        var orphan = CreateObject(Guid.NewGuid(), new Vector3(5, 5, 5)) with { LocalId = 13, ParentLocalId = 99 };
        var unplacedRoot = CreateObject(Guid.NewGuid(), Vector3.Zero) with { LocalId = 20, ParentLocalId = 1 };
        var belowUnplaced = CreateObject(Guid.NewGuid(), Vector3.One) with { LocalId = 21, ParentLocalId = 20 };
        var rootWorld = Matrix4x4.CreateTranslation(100, 100, 20);
        var rootLocal = Matrix4x4.CreateTranslation(0, 0, 1);
        foreach (var objects in new WorldSceneObject[][]
        {
            [root, child, grandchild, orphan, unplacedRoot, belowUnplaced],
            [belowUnplaced, grandchild, orphan, child, unplacedRoot, root],
        })
        {
            var byLocalId = objects.ToDictionary(worldObject => worldObject.LocalId);
            var world = new Dictionary<Guid, Matrix4x4> { [root.Id] = rootWorld };
            var local = new Dictionary<Guid, Matrix4x4> { [root.Id] = rootLocal };

            WorldAttachmentTransforms.ResolveChildren(objects, byLocalId, world, local);

            var expectedChild = WorldAttachmentTransforms.ComposeChild(child, rootWorld);
            Assert.Equal(expectedChild, world[child.Id]);
            Assert.Equal(WorldAttachmentTransforms.ComposeChild(grandchild, expectedChild), world[grandchild.Id]);
            Assert.Equal(
                WorldAttachmentTransforms.ComposeChild(grandchild, WorldAttachmentTransforms.ComposeChild(child, rootLocal)),
                local[grandchild.Id]);
            Assert.Equal(3, world.Count);
            Assert.Equal(3, local.Count);
        }

        // A placement already present is kept, and the two maps resolve independently.
        var kept = Matrix4x4.CreateTranslation(7, 7, 7);
        var mixedObjects = new[] { root, child, grandchild };
        var mixedWorld = new Dictionary<Guid, Matrix4x4> { [root.Id] = rootWorld, [child.Id] = kept };
        var mixedLocal = new Dictionary<Guid, Matrix4x4>();
        WorldAttachmentTransforms.ResolveChildren(mixedObjects, mixedObjects.ToDictionary(worldObject => worldObject.LocalId), mixedWorld, mixedLocal);
        Assert.Equal(kept, mixedWorld[child.Id]);
        Assert.Equal(WorldAttachmentTransforms.ComposeChild(grandchild, kept), mixedWorld[grandchild.Id]);
        Assert.Empty(mixedLocal);
    }

    [Fact]
    public void ACachedCellFollowsTheObjectsInsideTheBuildRing()
    {
        // Two prims in one 32 m cell, 98 m and 110 m from the first camera position; the ring reaches 100 m.
        var scene = new WorldScene();
        var nearId = Guid.NewGuid();
        var farId = Guid.NewGuid();
        scene.AddOrUpdate(CreateObject(nearId, new Vector3(98, 10, 0)) with { LocalId = 10 });
        scene.AddOrUpdate(CreateObject(farId, new Vector3(110, 10, 0)) with { LocalId = 11 });
        var cache = new WorldStaticCellCache();
        var snapshot = scene.Capture();
        WorldMesh BuildFrom(float cameraX) => WorldMeshBuilder.Build(
            snapshot,
            new Vector3(cameraX, 10, 0),
            100,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);

        var first = BuildFrom(0);
        Assert.Contains(first.StaticCells, layout => layout.ContainsObject(nearId));
        Assert.DoesNotContain(first.StaticCells, layout => layout.ContainsObject(farId));

        // Ten metres closer the second prim is in range. The camera's distance to the cell changed by a tenth,
        // inside the band that replays a cached cell, and the scene did not change.
        var closer = BuildFrom(10);
        Assert.Contains(closer.StaticCells, layout => layout.ContainsObject(nearId));
        Assert.Contains(closer.StaticCells, layout => layout.ContainsObject(farId));

        // With the same objects in range the cell is replayed.
        var hits = cache.Hits;
        BuildFrom(11);
        Assert.Equal(hits + WorldScene.StaticCellCount, cache.Hits);

        // Left behind, the cell goes as soon as nothing of it is in range.
        var behind = BuildFrom(-12);
        Assert.DoesNotContain(behind.StaticCells, layout => layout.ContainsObject(nearId));
        Assert.DoesNotContain(behind.StaticCells, layout => layout.ContainsObject(farId));
    }

    [Fact]
    public void ALinksetThatTurnsIsBuiltAnewInEveryCellItTouches()
    {
        var scene = new WorldScene();
        var root = CreateObject(Guid.NewGuid(), new Vector3(10, 10, 0)) with { LocalId = 20 };
        var child = CreateObject(Guid.NewGuid(), new Vector3(40, 0, 0)) with { LocalId = 21, ParentLocalId = 20 };
        scene.AddOrUpdate(root);
        scene.AddOrUpdate(child);
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(200, 200, 0)) with { LocalId = 30 });
        var cache = new WorldStaticCellCache();
        WorldMesh Build(WorldStaticCellCache cells) => WorldMeshBuilder.Build(
            scene.Capture(),
            new Vector3(100, 100, 0),
            400,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cells,
            reuseStaticCells: true);
        Build(cache);

        scene.AddOrUpdate(root with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f), Color = new Vector4(0, 1, 0, 1) });
        var misses = cache.Misses;
        var reused = Build(cache);
        Assert.Equal(misses + 3, cache.Misses);

        var fresh = Build(new WorldStaticCellCache());
        Assert.Equal(fresh.StaticCells.Count, reused.StaticCells.Count);
        for (var index = 0; index < fresh.StaticCells.Count; index++)
        {
            Assert.Equal(fresh.StaticCells[index].ContainsObject(child.Id), reused.StaticCells[index].ContainsObject(child.Id));
            Assert.Equal(fresh.StaticCells[index].ContainsObject(root.Id), reused.StaticCells[index].ContainsObject(root.Id));
        }

        Assert.Equal(
            fresh.StaticCells.Select(static cell => (cell.Center, cell.BoundsRadius)),
            reused.StaticCells.Select(static cell => (cell.Center, cell.BoundsRadius)));
    }

    [Fact]
    public void StaticCellCacheReplaysUnchangedCellsExactly()
    {
        var scene = new WorldScene();
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var firstObject = CreateObject(firstId, new Vector3(10, 10, 0)) with { LocalId = 10 };
        var secondObject = CreateObject(secondId, new Vector3(60, 60, 0)) with { LocalId = 11 };
        scene.AddOrUpdate(firstObject);
        scene.AddOrUpdate(secondObject);

        var cache = new WorldStaticCellCache();
        var snapshot = scene.Capture();
        var cold = WorldMeshBuilder.Build(
            snapshot,
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);
        var cacheHitsAfterCold = cache.Hits;
        var cacheMissesAfterCold = cache.Misses;

        var warm = WorldMeshBuilder.Build(
            snapshot,
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);

        Assert.Equal(0, cacheHitsAfterCold);
        Assert.Equal(WorldScene.StaticCellCount, cacheMissesAfterCold);
        Assert.Equal(WorldScene.StaticCellCount, cache.Hits);
        Assert.Equal(WorldScene.StaticCellCount, cache.CachedCells);
        Assert.Empty(cold.Vertices);
        Assert.Empty(cold.Indices);
        Assert.Equal(cold.StaticCells.Count, warm.StaticCells.Count);
        foreach (var coldLayout in cold.StaticCells)
        {
            var warmLayout = warm.StaticCells.Single(layout => layout.CellIndex == coldLayout.CellIndex);
            Assert.Equal(coldLayout.VertexCount, warmLayout.VertexCount);
            Assert.Equal(coldLayout.LocalIndices, warmLayout.LocalIndices);
            Assert.Equal(coldLayout.BatchCount, warmLayout.BatchCount);
            Assert.Equal(coldLayout.IndexCount, warmLayout.IndexCount);
        }

        Assert.Equal(cold.Batches.Count, warm.Batches.Count);
        Assert.Contains(warm.StaticCells, layout => layout.ContainsObject(firstId));
        Assert.Contains(warm.StaticCells, layout => layout.ContainsObject(secondId));

        var hitsBeforeChange = cache.Hits;
        var missesBeforeChange = cache.Misses;
        scene.AddOrUpdate(firstObject with { Color = new Vector4(1, 0, 0, 1) });
        var changedSnapshot = scene.Capture();
        var changed = WorldMeshBuilder.Build(
            changedSnapshot,
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);

        Assert.Equal(hitsBeforeChange + WorldScene.StaticCellCount - 1, cache.Hits);
        Assert.Equal(missesBeforeChange + 1, cache.Misses);
        // The tint is baked into the static cell's vertex colours (BakeStaticTint); the material stays white.
        Assert.Contains(changed.StaticCells, layout => layout.ContainsObject(firstId) && HasPackedColor(layout.PackedVertices, 255, 0, 0));
        Assert.DoesNotContain(changed.Batches, batch => batch.Material.Color == new Vector4(1, 0, 0, 1));
        Assert.Contains(changed.StaticCells, layout => layout.ContainsObject(secondId));

        var rebuilt = WorldMeshBuilder.Build(
            changedSnapshot,
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: false);
        Assert.Contains(rebuilt.StaticCells, layout => layout.ContainsObject(firstId));
    }

    private static bool HasPackedColor(byte[]? packed, byte red, byte green, byte blue)
    {
        if (packed is null)
        {
            return false;
        }

        for (var offset = WorldVertexPacker.ColorByteOffset; offset + 2 < packed.Length; offset += WorldVertexPacker.Stride)
        {
            if (packed[offset] == red && packed[offset + 1] == green && packed[offset + 2] == blue)
            {
                return true;
            }
        }

        return false;
    }

    [Fact]
    public void StaticCellObjectCacheReusesUnchangedObjectsAndMatchesFreshBuild()
    {
        var scene = new WorldScene();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        var positions = new[]
        {
            new Vector3(2, 2, 0),
            new Vector3(4, 6, 0),
            new Vector3(8, 3, 0),
            new Vector3(10, 10, 0),
        };
        for (var index = 0; index < ids.Length; index++)
        {
            scene.AddOrUpdate(CreateObject(ids[index], positions[index]) with { LocalId = (uint)(10 + index) });
        }

        var cache = new WorldStaticCellCache();
        var cold = WorldMeshBuilder.Build(
            scene.Capture(),
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);
        Assert.True(cache.ObjectCacheBytes > 0);
        Assert.Equal(4, cache.ObjectMisses);
        Assert.Equal(0, cache.ObjectHits);
        Assert.Contains(cold.StaticCells, layout => layout.ContainsObject(ids[0]));

        // Change one object's color (the default face material when FaceMaterials is empty), which
        // bumps the cell serial and invalidates the whole-cell cache but not the other objects.
        scene.AddOrUpdate(CreateObject(ids[1], positions[1]) with
        {
            LocalId = 11,
            Color = new Vector4(0.2f, 0.6f, 0.9f, 1f),
        });
        var snapshot = scene.Capture();
        var warm = WorldMeshBuilder.Build(
            snapshot,
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);
        Assert.Equal(5, cache.ObjectMisses);
        Assert.Equal(3, cache.ObjectHits);

        var fresh = WorldMeshBuilder.Build(
            snapshot,
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: new WorldStaticCellCache(),
            reuseStaticCells: false);
        var warmCell = Assert.Single(warm.StaticCells, layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0));
        var freshCell = Assert.Single(fresh.StaticCells, layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0));
        Assert.Equal(freshCell.PackedVertices, warmCell.PackedVertices);
        Assert.Equal(freshCell.LocalIndices, warmCell.LocalIndices);
        Assert.Equal(freshCell.PickTags, warmCell.PickTags);
        Assert.Equal(freshCell.Materials, warmCell.Materials);
        Assert.Equal(freshCell.LocalBatches.Count, warmCell.LocalBatches.Count);
        for (var index = 0; index < freshCell.LocalBatches.Count; index++)
        {
            Assert.Equal(freshCell.LocalBatches[index].StartIndex, warmCell.LocalBatches[index].StartIndex);
            Assert.Equal(freshCell.LocalBatches[index].IndexCount, warmCell.LocalBatches[index].IndexCount);
            Assert.Equal(freshCell.LocalBatches[index].Material.TextureId, warmCell.LocalBatches[index].Material.TextureId);
        }
    }

    [Fact]
    public void StaticCellContentReuseSkipsReassemblyAndTracksTextureAlpha()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var textureId = Guid.NewGuid();
        var worldObject = CreateObject(id, new Vector3(4, 4, 0)) with
        {
            LocalId = 10,
            FaceMaterials = [new WorldSurfaceMaterial { TextureId = textureId }],
        };
        scene.AddOrUpdate(worldObject);
        var cache = new WorldStaticCellCache();
        var cold = WorldMeshBuilder.Build(
            scene.Capture(),
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);
        var coldCell = Assert.Single(cold.StaticCells, layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0));

        // The region handle is consumed by static-build metadata but is not part of the static
        // object cache key, so the update bumps the cell serial and every fragment still replays
        // the same object geometry.
        scene.AddOrUpdate(worldObject with { RegionHandle = 1UL });
        var warm = WorldMeshBuilder.Build(
            scene.Capture(),
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);
        var warmCell = Assert.Single(warm.StaticCells, layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0));
        Assert.Equal(1, cache.ObjectHits);
        Assert.Same(coldCell.PackedVertices, warmCell.PackedVertices);
        Assert.Same(coldCell.LocalIndices, warmCell.LocalIndices);
        Assert.Same(coldCell.LocalBatches, warmCell.LocalBatches);

        // An unrelated opaque texture arrival keeps the resolved alpha unchanged and still reuses.
        scene.ApplyTexture(new WorldTextureAsset(Guid.NewGuid(), 1, 1, [10, 20, 30, 255], HasAlpha: false));
        scene.AddOrUpdate(worldObject with { RegionHandle = 2UL });
        var unrelated = WorldMeshBuilder.Build(
            scene.Capture(),
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);
        var unrelatedCell = Assert.Single(unrelated.StaticCells, layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0));
        Assert.Same(coldCell.PackedVertices, unrelatedCell.PackedVertices);

        // The face texture gaining alpha changes auto-detected alpha, so the cell must reassemble and
        // emit a blend batch matching a fresh build.
        scene.ApplyTexture(new WorldTextureAsset(textureId, 1, 1, [255, 255, 255, 128], HasAlpha: true));
        // Another cell-serial bump takes the rebuild path where content reuse compares the texture
        // alpha revision and must reassemble.
        scene.AddOrUpdate(worldObject with { RegionHandle = 3UL });
        var alphaSnapshot = scene.Capture();
        var alpha = WorldMeshBuilder.Build(
            alphaSnapshot,
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);
        var alphaCell = Assert.Single(alpha.StaticCells, layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0));
        // Identical fragments: the immutable vertex-side arrays are shared, only batches are rebuilt.
        Assert.Same(coldCell.PackedVertices, alphaCell.PackedVertices);
        Assert.NotSame(coldCell.LocalIndices, alphaCell.LocalIndices);
        Assert.False(alphaCell.Reused);
        Assert.Contains(alphaCell.LocalBatches, batch => batch.Material.AlphaMode == WorldAlphaMode.Blend);

        var fresh = WorldMeshBuilder.Build(
            alphaSnapshot,
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: new WorldStaticCellCache(),
            reuseStaticCells: false);
        var freshCell = Assert.Single(fresh.StaticCells, layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0));
        Assert.Equal(StaticCellTestHelper.WithoutTableCodes(freshCell.PackedVertices), StaticCellTestHelper.WithoutTableCodes(alphaCell.PackedVertices));
        Assert.Equal(freshCell.LocalIndices, alphaCell.LocalIndices);
        Assert.Equal(freshCell.LocalBatches.Count, alphaCell.LocalBatches.Count);
        for (var index = 0; index < freshCell.LocalBatches.Count; index++)
        {
            Assert.Equal(freshCell.LocalBatches[index].StartIndex, alphaCell.LocalBatches[index].StartIndex);
            Assert.Equal(freshCell.LocalBatches[index].IndexCount, alphaCell.LocalBatches[index].IndexCount);
            Assert.Equal(freshCell.LocalBatches[index].Material.AlphaMode, alphaCell.LocalBatches[index].Material.AlphaMode);
        }
    }

    [Fact]
    public void NonGeometryObjectUpdatesDoNotBumpStaticRevision()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var worldObject = CreateObject(id, new Vector3(4, 4, 0)) with { LocalId = 10 };
        scene.AddOrUpdate(worldObject);
        var staticRevision = scene.StaticRevision;
        var revision = scene.Revision;
        var cellSerial = scene.Capture();

        // Hover text/colour, flags and click action are snapshot/UI state, not static mesh input.
        scene.AddOrUpdate(worldObject with
        {
            HoverText = "hello",
            HoverTextColor = new Vector4(0.2f, 0.4f, 0.8f, 1f),
            ClickAction = ObjectClickAction.Touch,
        });
        Assert.True(scene.Revision > revision);
        Assert.Equal(staticRevision, scene.StaticRevision);
        var afterUi = scene.Capture();
        Assert.Equal(cellSerial.StaticCellSerials, afterUi.StaticCellSerials);
        Assert.Equal("hello", afterUi.Objects.Single(item => item.Id == id).HoverText);

        // Geometry, transform and metadata consumed by static builds still bump.
        scene.AddOrUpdate(worldObject with { RegionHandle = 77UL });
        Assert.True(scene.StaticRevision > staticRevision);
        staticRevision = scene.StaticRevision;
        scene.AddOrUpdate(worldObject with { Position = new Vector3(6, 4, 0) });
        Assert.True(scene.StaticRevision > staticRevision);
    }

    [Fact]
    public void AnimeshPaletteChangesInvalidateOnlyTheAffectedStaticCell()
    {
        var scene = new WorldScene();
        var animatedId = Guid.NewGuid();
        var staticId = Guid.NewGuid();
        scene.AddOrUpdate(CreateObject(animatedId, new Vector3(10, 10, 0)) with { LocalId = 10 });
        scene.AddOrUpdate(CreateObject(staticId, new Vector3(60, 60, 0)) with { LocalId = 11 });
        var cache = new WorldStaticCellCache();
        var snapshot = scene.Capture();
        var bind = WorldMeshBuilder.Build(
            snapshot,
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);
        Assert.Contains(bind.StaticCells, layout => layout.ContainsObject(animatedId));

        // ObjectAnimation does not bump scene cell serials, so the palette membership itself must
        // invalidate the animated object's cell and only that cell.
        var hitsBefore = cache.Hits;
        var missesBefore = cache.Misses;
        var palettes = new Dictionary<Guid, Matrix4x4[]>
        {
            [animatedId] = [Matrix4x4.Identity],
        };
        var animated = WorldMeshBuilder.Build(
            snapshot,
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true,
            animeshPalettes: palettes);

        Assert.Equal(WorldScene.StaticCellCount - 1, cache.Hits - hitsBefore);
        Assert.Equal(1, cache.Misses - missesBefore);
        Assert.DoesNotContain(animated.StaticCells, layout => layout.ContainsObject(animatedId));
        Assert.Contains(animated.StaticCells, layout => layout.ContainsObject(staticId));
    }

    [Fact]
    public void CameraMovesReuseCellsWhoseLodDistanceDidNotChange()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(10, 10, 0)) with { LocalId = 10 });
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(220, 220, 0)) with { LocalId = 11 });
        var cache = new WorldStaticCellCache();
        var snapshot = scene.Capture();
        WorldMeshBuilder.Build(
            snapshot,
            Vector3.Zero,
            400,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);
        var moved = WorldMeshBuilder.Build(
            snapshot,
            new Vector3(40, 0, 0),
            400,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);

        Assert.False(moved.StaticCells.Single(layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0)).Reused);
        Assert.True(moved.StaticCells.Single(layout => layout.CellIndex == StaticCellTestHelper.RegionCell(54)).Reused);
    }

    [Fact]
    public void TerrainChangesInvalidateTheCachedBaseCell()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 16, new float[16 * 16]));
        var cache = new WorldStaticCellCache();
        var snapshot = scene.Capture();
        WorldMeshBuilder.Build(
            snapshot,
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);
        var warm = WorldMeshBuilder.Build(
            snapshot,
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);

        Assert.True(warm.StaticCells.Single(layout => layout.CellIndex == -1).Reused);

        var heights = Enumerable.Repeat(3f, 16 * 16).ToArray();
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 16, heights));
        var changed = WorldMeshBuilder.Build(
            scene.Capture(),
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);

        Assert.False(changed.StaticCells.Single(layout => layout.CellIndex == -1).Reused);
    }

    [Fact]
    public void TerrainRevisionTracksPatchesMaterialAndWater()
    {
        var scene = new WorldScene();
        var before = scene.Capture().TerrainRevision;
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 16, new float[16 * 16]));
        var afterPatch = scene.Capture().TerrainRevision;
        Assert.True(afterPatch > before);

        scene.SetWaterHeight(20);
        var afterWater = scene.Capture().TerrainRevision;
        Assert.True(afterWater > afterPatch);

        scene.SetTerrainMaterial(new WorldTerrainMaterial(
            [Guid.NewGuid()],
            [0f],
            [1f]));
        Assert.True(scene.Capture().TerrainRevision > afterWater);
    }

    [Fact]
    public void MotionOnlyDetectionComparesRecreatedFaceMaterialsByValue()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var textureId = Guid.NewGuid();
        var original = CreateObject(id, new Vector3(1, 2, 3)) with
        {
            LocalId = 10,
            FaceMaterials = [new WorldSurfaceMaterial { Color = new Vector4(0.2f, 0.4f, 0.6f, 1), TextureId = textureId }],
        };
        scene.AddOrUpdate(original);
        var afterAdd = scene.Capture();

        var moved = original with
        {
            Position = new Vector3(4, 5, 6),
            FaceMaterials = [new WorldSurfaceMaterial { Color = new Vector4(0.2f, 0.4f, 0.6f, 1), TextureId = textureId }],
        };
        scene.AddOrUpdate(moved);
        var afterMove = scene.Capture();

        Assert.True(Assert.Single(afterMove.Objects).IsMoving);
        Assert.True(afterMove.Revision > afterAdd.Revision);

        var movedAgain = moved with
        {
            Position = new Vector3(7, 8, 9),
            FaceMaterials = [new WorldSurfaceMaterial { Color = new Vector4(0.2f, 0.4f, 0.6f, 1), TextureId = textureId }],
        };
        Assert.True(scene.IsMotionOnlyUpdate(id, movedAgain));
        Assert.False(scene.IsMotionOnlyUpdate(id, movedAgain with { Color = new Vector4(1, 0, 0, 1) }));
        Assert.False(scene.IsMotionOnlyUpdate(Guid.NewGuid(), movedAgain));

        scene.AddOrUpdate(movedAgain);

        Assert.Equal(afterMove.Revision, scene.Capture().Revision);
        Assert.True(Assert.Single(scene.Capture().Objects).IsMoving);
    }

    [Fact]
    public void StaticCellBuildReportsPerCellLayouts()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 16, new float[16 * 16]));
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        scene.AddOrUpdate(CreateObject(firstId, new Vector3(10, 10, 2)) with { LocalId = 10 });
        scene.AddOrUpdate(CreateObject(secondId, new Vector3(60, 60, 2)) with { LocalId = 11 });

        var cache = new WorldStaticCellCache();
        var mesh = WorldMeshBuilder.Build(
            scene.Capture(),
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);

        Assert.NotEmpty(mesh.StaticCells);
        Assert.Empty(mesh.Vertices);
        Assert.Empty(mesh.Indices);
        Assert.Equal(mesh.EffectiveIndexCount, mesh.StaticCells.Sum(layout => layout.IndexCount));
        Assert.Contains(mesh.StaticCells, layout => layout.CellIndex == -1 && layout.BatchCount > 0);

        var firstCell = mesh.StaticCells.Single(layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0));
        // Static-builder cells retain the GPU-packed vertices plus one pick tag per vertex instead of
        // the full 112-byte WorldVertex array.
        Assert.NotNull(firstCell.PackedVertices);
        Assert.True(firstCell.PackedVertices!.Length > 0);
        Assert.Equal(firstCell.VertexCount * WorldVertexPacker.Stride, firstCell.PackedVertices.Length);
        Assert.NotNull(firstCell.PickTags);
        Assert.Equal(firstCell.VertexCount, firstCell.PickTags!.Length);
        Assert.True(firstCell.ContainsObject(firstId));

        foreach (var layout in mesh.StaticCells)
        {
            Assert.All(layout.LocalBatches, batch =>
            {
                Assert.InRange(batch.StartIndex, 0, layout.LocalIndices.Length);
                Assert.InRange(batch.StartIndex + batch.IndexCount, 0, layout.LocalIndices.Length);
            });
        }

        // Picking must walk each cell's own arrays (packed tags resolve the object and touch face).
        var ray = new WorldRay(new Vector3(10, 10, -10), -Vector3.UnitY);
        Assert.True(WorldMeshPicker.TryPick(mesh, ray, out var pickedId, out _, includeTerrain: false));
        Assert.Equal(firstId, pickedId);
        Assert.True(WorldMeshPicker.TryPickSurface(mesh, ray, out var surfacePick, includeTerrain: true));
        Assert.Equal(firstId, surfacePick.ObjectId);
    }

    [Fact]
    public void StaticCellLayoutsMarkReusedCells()
    {
        var scene = new WorldScene();
        var firstObject = CreateObject(Guid.NewGuid(), new Vector3(10, 10, 0)) with { LocalId = 10 };
        var secondObject = CreateObject(Guid.NewGuid(), new Vector3(60, 60, 0)) with { LocalId = 11 };
        scene.AddOrUpdate(firstObject);
        scene.AddOrUpdate(secondObject);

        var cache = new WorldStaticCellCache();
        var snapshot = scene.Capture();
        var cold = WorldMeshBuilder.Build(
            snapshot,
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);
        var warm = WorldMeshBuilder.Build(
            snapshot,
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);

        Assert.All(cold.StaticCells, layout => Assert.False(layout.Reused));
        Assert.All(warm.StaticCells, layout => Assert.True(layout.Reused));
        Assert.Equal(cold.StaticCells.Count, warm.StaticCells.Count);
        foreach (var coldLayout in cold.StaticCells)
        {
            var warmLayout = warm.StaticCells.Single(layout => layout.CellIndex == coldLayout.CellIndex);
            Assert.Equal(coldLayout.Vertices, warmLayout.Vertices);
            Assert.Equal(coldLayout.LocalIndices, warmLayout.LocalIndices);
        }

        Assert.Equal(cold.Batches.Count, warm.Batches.Count);

        scene.AddOrUpdate(firstObject with { Color = new Vector4(1, 0, 0, 1) });
        var changed = WorldMeshBuilder.Build(
            scene.Capture(),
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: true);

        Assert.False(changed.StaticCells.Single(layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0)).Reused);
        Assert.True(changed.StaticCells.Single(layout => layout.CellIndex == StaticCellTestHelper.RegionCell(9)).Reused);
    }

    [Fact]
    public void MovingPrimsBuildLocalGeometryWithModelBatches()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var original = CreateObject(id, new Vector3(50, 0, 0));
        scene.AddOrUpdate(original);
        scene.AddOrUpdate(original with { Position = new Vector3(60, 0, 0) });
        var snapshot = scene.Capture();
        var moving = Assert.Single(snapshot.Objects);

        var mesh = WorldMeshBuilder.Build(
            snapshot,
            new Vector3(60, 0, 0),
            64,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Flexible,
            publishedStaticRevision: moving.MovingSinceRevision);

        Assert.NotEmpty(mesh.Vertices);
        Assert.All(mesh.Vertices, vertex =>
        {
            Assert.Equal(id, vertex.ModelObjectId);
            Assert.InRange(vertex.Position.Length(), 0f, 2f);
        });
        Assert.All(mesh.Batches, batch => Assert.Equal(id, batch.ModelObjectId));

        var ray = new WorldRay(new Vector3(60, 5, 0), -Vector3.UnitY);
        Assert.True(WorldMeshPicker.TryPick(
            mesh,
            ray,
            out var pickedId,
            out _,
            includeTerrain: false,
            objectId => scene.TryGetRenderTransform(objectId, out var transform) ? transform : Matrix4x4.Identity));
        Assert.Equal(id, pickedId);
    }

    [Fact]
    public void ModelSpaceBlendFacesSharingMaterialMergeIntoOneBatch()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var material = new WorldSurfaceMaterial
        {
            Color = new Vector4(1, 1, 1, 0.5f),
            AlphaMode = WorldAlphaMode.Blend,
        };
        var original = CreateObject(id, new Vector3(50, 0, 0)) with
        {
            FaceMaterials = Enumerable.Repeat(material, 6).ToArray(),
        };
        scene.AddOrUpdate(original);
        scene.AddOrUpdate(original with { Position = new Vector3(60, 0, 0) });
        var moving = Assert.Single(scene.Capture().Objects);

        var mesh = WorldMeshBuilder.Build(
            scene.Capture(),
            new Vector3(60, 0, 0),
            64,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Flexible,
            publishedStaticRevision: moving.MovingSinceRevision);

        // The object is drawn with one model transform, so its same-material blend faces are one
        // alpha batch; keeping one draw per face was pure submission overhead.
        var batch = Assert.Single(mesh.Batches);
        Assert.Equal(id, batch.ModelObjectId);
        Assert.Equal(WorldAlphaMode.Blend, batch.Material.AlphaMode);
    }

    [Fact]
    public void ModelSpaceBaseTextureTransformsBakeIntoUvAndMerge()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var materials = Enumerable.Range(0, 6)
            .Select(index => new WorldSurfaceMaterial
            {
                Color = Vector4.One,
                TextureScale = new Vector2(1f + index * 0.1f, 1f - index * 0.05f),
                TextureOffset = new Vector2(index * 0.05f, index * 0.025f),
                TextureRotation = index * 0.1f,
                AlphaMode = WorldAlphaMode.Opaque,
            })
            .ToArray();
        var original = CreateObject(id, new Vector3(50, 0, 0)) with { FaceMaterials = materials };
        scene.AddOrUpdate(original);
        scene.AddOrUpdate(original with { Position = new Vector3(60, 0, 0) });
        var moving = Assert.Single(scene.Capture().Objects);

        var mesh = WorldMeshBuilder.Build(
            scene.Capture(),
            new Vector3(60, 0, 0),
            64,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Flexible,
            publishedStaticRevision: moving.MovingSinceRevision);

        // Faces differing only by the legacy base-texture transform now share one batch.
        var batch = Assert.Single(mesh.Batches);
        Assert.True(batch.Material.TextureTransformBaked);
        Assert.Equal(Vector2.One, batch.Material.TextureScale);
        Assert.Equal(Vector2.Zero, batch.Material.TextureOffset);
        Assert.Equal(0f, batch.Material.TextureRotation);
        Assert.NotEmpty(mesh.Vertices);
        foreach (var vertex in mesh.Vertices)
        {
            Assert.InRange(vertex.MaterialSlot, 0, materials.Length - 1);
            var expected = materials[vertex.MaterialSlot].GetShaderTextureTransform().Apply(vertex.TextureCoordinate1);
            Assert.Equal(expected.X, vertex.TextureCoordinate.X, 4);
            Assert.Equal(expected.Y, vertex.TextureCoordinate.Y, 4);
        }
    }

    [Fact]
    public void StaticPrimBaseTextureTransformsBakeIntoUvAndMerge()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var textureId = Guid.NewGuid();
        var materials = Enumerable.Range(0, 6)
            .Select(index => new WorldSurfaceMaterial
            {
                Color = Vector4.One,
                TextureId = textureId,
                AlphaMode = WorldAlphaMode.Opaque,
                TextureScale = new Vector2(1f + index * 0.1f, 1f - index * 0.05f),
                TextureOffset = new Vector2(index * 0.05f, index * 0.025f),
                TextureRotation = index * 0.1f,
            })
            .ToArray();
        scene.AddOrUpdate(CreateObject(id, new Vector3(50, 0, 0)) with { FaceMaterials = materials });
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(60, 0, 0)) with { FaceMaterials = materials });

        var mesh = WorldMeshBuilder.Build(
            scene.Capture(),
            new Vector3(55, 0, 0),
            64,
            includeAvatars: false);

        // World-space prim faces bake their legacy base-texture transform like model-space faces, so
        // the six per-face transforms and both prims share one opaque draw batch.
        var batch = Assert.Single(mesh.Batches);
        Assert.True(batch.Material.TextureTransformBaked);
        Assert.Equal(Vector2.One, batch.Material.TextureScale);
        Assert.Equal(Vector2.Zero, batch.Material.TextureOffset);
        Assert.Equal(0f, batch.Material.TextureRotation);
        Assert.NotEmpty(mesh.Vertices);
        var faceIndices = Assert.IsAssignableFrom<IReadOnlyList<int>>(mesh.MaterialFaceIndices);
        foreach (var vertex in mesh.Vertices)
        {
            Assert.InRange(vertex.MaterialSlot, 0, faceIndices.Count - 1);
            var face = faceIndices[vertex.MaterialSlot];
            Assert.InRange(face, 0, materials.Length - 1);
            var expected = materials[face].GetShaderTextureTransform().Apply(vertex.TextureCoordinate1);
            Assert.Equal(expected.X, vertex.TextureCoordinate.X, 4);
            Assert.Equal(expected.Y, vertex.TextureCoordinate.Y, 4);
        }
    }

    [Fact]
    public void StaticCellPrimBaseTextureTransformsBakeIntoPackedUvAndMerge()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var textureId = Guid.NewGuid();
        var materials = Enumerable.Range(0, 6)
            .Select(index => new WorldSurfaceMaterial
            {
                Color = Vector4.One,
                TextureId = textureId,
                AlphaMode = WorldAlphaMode.Opaque,
                TextureScale = new Vector2(1f + index * 0.1f, 1f - index * 0.05f),
                TextureOffset = new Vector2(index * 0.05f, index * 0.025f),
                TextureRotation = index * 0.1f,
            })
            .ToArray();
        scene.AddOrUpdate(CreateObject(id, new Vector3(10, 10, 0)) with { FaceMaterials = materials });

        var mesh = WorldMeshBuilder.Build(
            scene.Capture(),
            new Vector3(10, 10, 0),
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: new WorldStaticCellCache(),
            reuseStaticCells: true);

        var cell = mesh.StaticCells.Single(layout => layout.ContainsObject(id));
        var batch = Assert.Single(cell.LocalBatches);
        Assert.True(batch.Material.TextureTransformBaked);
        Assert.Equal(Vector2.One, batch.Material.TextureScale);
        Assert.Equal(Vector2.Zero, batch.Material.TextureOffset);
        Assert.Equal(0f, batch.Material.TextureRotation);
        var packed = Assert.IsType<byte[]>(cell.PackedVertices);
        var tags = Assert.IsType<uint[]>(cell.PickTags);
        Assert.Equal(packed.Length / WorldVertexPacker.Stride, tags.Length);
        for (var index = 0; index < tags.Length; index++)
        {
            var face = (int)(tags[index] & 0xFF);
            Assert.InRange(face, 0, materials.Length - 1);
            var uv0 = WorldVertexPacker.ReadTextureCoordinate(packed, index);
            var uv1 = WorldVertexPacker.ReadTextureCoordinate1(packed, index);
            var expected = materials[face].GetShaderTextureTransform().Apply(uv1);
            // Packed UVs are half floats; split profile points (1/3, 2/3) are not exact in them.
            Assert.InRange(uv0.X - expected.X, -0.002f, 0.002f);
            Assert.InRange(uv0.Y - expected.Y, -0.002f, 0.002f);
        }
    }

    [Fact]
    public void StaticBlendFacesBakeIntoOneBatch()
    {
        var scene = new WorldScene();
        var textureId = Guid.NewGuid();
        var materials = Enumerable.Range(0, 6)
            .Select(index => new WorldSurfaceMaterial
            {
                Color = new Vector4(1, 1, 1, 0.5f),
                TextureId = textureId,
                AlphaMode = WorldAlphaMode.Blend,
                TextureScale = new Vector2(1f + index * 0.1f, 1f),
                TextureOffset = new Vector2(index * 0.05f, 0f),
            })
            .ToArray();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(50, 0, 0)) with { FaceMaterials = materials });

        var mesh = WorldMeshBuilder.Build(
            scene.Capture(),
            new Vector3(55, 0, 0),
            64,
            includeAvatars: false);

        // Blended faces bake their transform like opaque faces; the per-object 8 m sort bucket
        // keeps the merged transparent batch locally ordered.
        var batch = Assert.Single(mesh.Batches);
        Assert.True(batch.Material.TextureTransformBaked);
        Assert.Equal(WorldAlphaMode.Blend, batch.Material.AlphaMode);
        var faceIndices = mesh.MaterialFaceIndices;
        foreach (var vertex in mesh.Vertices)
        {
            Assert.InRange(vertex.MaterialSlot, 0, faceIndices.Count - 1);
            var face = faceIndices[vertex.MaterialSlot];
            Assert.InRange(face, 0, materials.Length - 1);
            var expected = materials[face].GetShaderTextureTransform().Apply(vertex.TextureCoordinate1);
            Assert.Equal(expected.X, vertex.TextureCoordinate.X, 4);
            Assert.Equal(expected.Y, vertex.TextureCoordinate.Y, 4);
        }
    }

    [Fact]
    public void WorldSpaceBlendFacesMergeWithinASpatialSortBucket()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var material = new WorldSurfaceMaterial
        {
            Color = new Vector4(1, 1, 1, 0.5f),
            AlphaMode = WorldAlphaMode.Blend,
        };
        scene.AddOrUpdate(CreateObject(id, new Vector3(50, 0, 0)) with
        {
            FaceMaterials = Enumerable.Repeat(material, 6).ToArray(),
        });

        var mesh = WorldMeshBuilder.Build(
            scene.Capture(),
            new Vector3(50, 0, 0),
            64,
            includeAvatars: false);

        // Static alpha faces no longer cost one draw call per face: same-material faces inside the
        // same 8 m sort bucket share a batch, so the six faces of one object are one submission.
        var batch = Assert.Single(mesh.Batches);
        Assert.Equal(WorldAlphaMode.Blend, batch.Material.AlphaMode);
        Assert.Equal(Guid.Empty, batch.ModelObjectId);
    }

    [Fact]
    public void WorldSpaceBlendFacesInDifferentSortBucketsStaySeparate()
    {
        var scene = new WorldScene();
        var material = new WorldSurfaceMaterial
        {
            Color = new Vector4(1, 1, 1, 0.5f),
            AlphaMode = WorldAlphaMode.Blend,
        };
        // x=50 and x=60 are in the same 32 m static cell but different 8 m sort buckets, so the two
        // objects' faces keep distinct back-to-front keys instead of merging across the cell.
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(50, 0, 0)) with
        {
            FaceMaterials = Enumerable.Repeat(material, 6).ToArray(),
        });
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(60, 0, 0)) with
        {
            FaceMaterials = Enumerable.Repeat(material, 6).ToArray(),
        });

        var mesh = WorldMeshBuilder.Build(
            scene.Capture(),
            new Vector3(55, 0, 0),
            128,
            includeAvatars: false);

        Assert.Equal(2, mesh.Batches.Count);
        Assert.All(mesh.Batches, batch => Assert.Equal(WorldAlphaMode.Blend, batch.Material.AlphaMode));
    }

    [Fact]
    public void RenderTransformMatchesResolvedObjectTransform()
    {
        var scene = new WorldScene();
        var parent = CreateObject(Guid.NewGuid(), new Vector3(10, 20, 30)) with
        {
            LocalId = 70,
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f),
            Scale = new Vector3(2, 1, 3),
        };
        var child = CreateObject(Guid.NewGuid(), new Vector3(1, 2, 3)) with
        {
            LocalId = 71,
            ParentLocalId = 70,
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.25f),
            Scale = new Vector3(0.5f, 2, 0.75f),
        };
        scene.AddOrUpdate(parent);
        scene.AddOrUpdate(child);

        var snapshot = scene.Capture();
        var byLocalId = snapshot.Objects.ToDictionary(worldObject => worldObject.LocalId);
        var expected = SecondLifeCoordinates.ResolveObjectTransform(child, byLocalId);

        Assert.True(scene.TryGetRenderTransform(child.Id, out var actual));
        var expectedValues = MatrixValues(expected);
        var actualValues = MatrixValues(actual);
        for (var index = 0; index < expectedValues.Length; index++)
        {
            Assert.InRange(actualValues[index], expectedValues[index] - 0.0001f, expectedValues[index] + 0.0001f);
        }
    }

    [Fact]
    public void ModelBatchesArePickedWithTheirCurrentTransform()
    {
        var id = Guid.NewGuid();
        var mesh = new WorldMesh(
            [
                new WorldVertex(Vector3.Zero, Vector3.UnitZ, Vector2.Zero, Vector4.One) { ObjectId = id },
                new WorldVertex(Vector3.UnitX, Vector3.UnitZ, Vector2.UnitX, Vector4.One) { ObjectId = id },
                new WorldVertex(Vector3.UnitY, Vector3.UnitZ, Vector2.UnitY, Vector4.One) { ObjectId = id },
            ],
            [0u, 1u, 2u],
            [
                new WorldDrawBatch(
                    0,
                    3,
                    new WorldSurfaceMaterial(),
                    Vector3.Zero,
                    false,
                    Array.Empty<Guid>())
                {
                    BoundingRadius = 1,
                    ModelObjectId = id,
                },
            ],
            new Dictionary<Guid, WorldTextureAsset>(),
            1);
        var ray = new WorldRay(new Vector3(10.2f, -1, 1), Vector3.Normalize(new Vector3(0, 1, -1)));
        var model = Matrix4x4.CreateTranslation(10, 0, 0);

        Assert.False(WorldMeshPicker.TryPick(mesh, ray, out _, out _));
        Assert.True(WorldMeshPicker.TryPick(
            mesh,
            ray,
            out var pickedId,
            out _,
            includeTerrain: false,
            objectId => objectId == id ? model : Matrix4x4.Identity));
        Assert.Equal(id, pickedId);
    }

    [Fact]
    public void BuildCullingDistanceCanExceedTheDrawDistance()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        scene.AddOrUpdate(CreateObject(id, new Vector3(50, 0, 0)));

        var nearOnly = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10, includeAvatars: false);
        var buffered = WorldMeshBuilder.Build(
            scene.Capture(),
            Vector3.Zero,
            10,
            includeAvatars: false,
            cullingDistance: 100);

        Assert.DoesNotContain(nearOnly.Vertices, vertex => vertex.ObjectId == id);
        Assert.Contains(buffered.Vertices, vertex => vertex.ObjectId == id);
    }

    [Fact]
    public void DynamicBuildCanExcludeOneAvatarsWornObjectsForMouselook()
    {
        var scene = new WorldScene();
        var selfId = new Guid("a1a1a1a1-a1a1-a1a1-a1a1-a1a1a1a1a1a1");
        var remoteId = new Guid("b2b2b2b2-b2b2-b2b2-b2b2-b2b2b2b2b2b2");
        var selfAttachmentId = new Guid("c3c3c3c3-c3c3-c3c3-c3c3-c3c3c3c3c3c3");
        var remoteAttachmentId = new Guid("d4d4d4d4-d4d4-d4d4-d4d4-d4d4d4d4d4d4");
        scene.AddOrUpdate(CreateAvatarObject(selfId, 30, new Vector3(20, 0, 20)));
        scene.AddOrUpdate(CreateAvatarObject(remoteId, 31, new Vector3(24, 0, 20)));
        scene.AddOrUpdate(CreateFlexibleAttachment(selfAttachmentId, 40, 30));
        scene.AddOrUpdate(CreateFlexibleAttachment(remoteAttachmentId, 41, 31));
        var simulator = new WorldFlexibleSimulator();
        var snapshot = scene.Capture(includeAttachmentState: true);

        WorldMesh Build(Guid excludeWornAvatarId) => WorldMeshBuilder.Build(
            snapshot,
            Vector3.Zero,
            200,
            includeAvatars: false,
            flexibleSimulator: simulator,
            timeSeconds: 0.5f,
            geometryFilter: WorldGeometryFilter.Flexible,
            excludeWornAvatarId: excludeWornAvatarId);

        var all = Build(Guid.Empty);
        Assert.Contains(all.Vertices, vertex => vertex.ObjectId == selfAttachmentId);
        Assert.Contains(all.Vertices, vertex => vertex.ObjectId == remoteAttachmentId);

        // First-person mouselook hides only the self avatar's worn flexible attachments.
        var mouselook = Build(selfId);
        Assert.DoesNotContain(mouselook.Vertices, vertex => vertex.ObjectId == selfAttachmentId);
        Assert.Contains(mouselook.Vertices, vertex => vertex.ObjectId == remoteAttachmentId);

        // Lite mode names the avatars drawn with their own geometry; a card's or a proxy's are left out.
        var liteDrawn = WorldMeshBuilder.Build(
            snapshot,
            Vector3.Zero,
            200,
            includeAvatars: false,
            flexibleSimulator: simulator,
            timeSeconds: 0.5f,
            geometryFilter: WorldGeometryFilter.Flexible,
            wornDynamicAvatars: new HashSet<Guid> { selfId });
        Assert.Contains(liteDrawn.Vertices, vertex => vertex.ObjectId == selfAttachmentId);
        Assert.DoesNotContain(liteDrawn.Vertices, vertex => vertex.ObjectId == remoteAttachmentId);

        static WorldSceneObject CreateAvatarObject(Guid id, uint localId, Vector3 position)
        {
            return new WorldSceneObject(
                id,
                localId,
                0,
                position,
                Quaternion.Identity,
                Vector3.One,
                WorldPrimitiveShape.Avatar,
                Vector4.One);
        }

        static WorldSceneObject CreateFlexibleAttachment(Guid id, uint localId, uint parentLocalId)
        {
            return new WorldSceneObject(
                id,
                localId,
                parentLocalId,
                new Vector3(0, 0, 0.9f),
                Quaternion.Identity,
                new Vector3(0.05f, 0.05f, 1f),
                WorldPrimitiveShape.Box,
                Vector4.One)
            {
                AttachmentPoint = 5,
                Parameters = new WorldPrimitiveParameters { PathCurve = 0x80 },
                Flexible = new WorldFlexibleParameters(0.5f, 0.5f, 10f, 4f, new Vector3(0.5f, 0, 0), 3),
                FaceMaterials = [new WorldSurfaceMaterial { Color = Vector4.One }],
            };
        }
    }

    [Fact]
    public void FlexiblePrimsBuildOnlyIntoTheDynamicGeometryFilter()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            Scale = new Vector3(0.05f, 0.05f, 1f),
            Parameters = new WorldPrimitiveParameters { PathCurve = 0x80 },
            Flexible = new WorldFlexibleParameters(0.5f, 0.5f, 10f, 4f, new Vector3(0.5f, 0, 0), 3),
        });
        var simulator = new WorldFlexibleSimulator();

        var staticMesh = WorldMeshBuilder.Build(
            scene.Capture(),
            Vector3.Zero,
            10,
            flexibleSimulator: simulator,
            timeSeconds: 0.5f,
            geometryFilter: WorldGeometryFilter.Static);
        var dynamicMesh = WorldMeshBuilder.Build(
            scene.Capture(),
            Vector3.Zero,
            10,
            flexibleSimulator: simulator,
            timeSeconds: 0.5f,
            geometryFilter: WorldGeometryFilter.Flexible);

        Assert.True(staticMesh.HasDynamicPrims);
        Assert.False(staticMesh.HasAnimatedObjects);
        Assert.Empty(staticMesh.Indices);
        Assert.NotEmpty(dynamicMesh.Indices);
        Assert.All(dynamicMesh.Vertices, vertex => Assert.True(IsFinite(vertex.Position)));
    }

    [Fact]
    public void FlexibleVolumeBendsTowardGravityAndUserForce()
    {
        // A thin strand keeps cross-section rotation from dominating the extents, so the tip position is measured.
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            Scale = new Vector3(0.05f, 0.05f, 1f),
            Parameters = new WorldPrimitiveParameters { PathCurve = 0x80 },
            Flexible = new WorldFlexibleParameters(0.5f, 0.5f, 10f, 4f, new Vector3(0.5f, 0, 0), 3),
        });
        var simulator = new WorldFlexibleSimulator();
        var initial = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10, flexibleSimulator: simulator, timeSeconds: 0);
        var flexible = initial;
        for (var step = 1; step <= 20; step++)
        {
            flexible = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10, flexibleSimulator: simulator, timeSeconds: step * 0.2f);
        }

        Assert.True(initial.HasAnimatedObjects);
        Assert.InRange(initial.Vertices.Max(vertex => vertex.Position.Y), 0.49f, 0.51f);
        Assert.NotEqual(MeshSignature(initial), MeshSignature(flexible));
        Assert.True(flexible.Vertices.Max(vertex => vertex.Position.X) > 0.1f);
        Assert.True(flexible.Vertices.Max(vertex => vertex.Position.Y) < 0.4f);
        Assert.All(flexible.Vertices, vertex => Assert.True(IsFinite(vertex.Position)));
    }

    [Fact]
    public void FlexiblePathCurveIsAnOpenLineBeforeSimulation()
    {
        // LLVolume selects LLDynamicPath for curve type 0x80. Until the flexible sections are
        // simulated, the path is the authored straight line, not a circular sweep (which made
        // flexi skirts render as balloons and flexi hair strands as spirals).
        var line = BuildObjectMesh(new WorldPrimitiveParameters
        {
            PathCurve = 0x10,
            ProfileCurve = 0x00,
            PathScaleX = 25,
        });
        var flexible = BuildObjectMesh(new WorldPrimitiveParameters
        {
            PathCurve = 0x80,
            ProfileCurve = 0x00,
            PathScaleX = 25,
        });

        Assert.Equal(MeshSignature(line), MeshSignature(flexible));
        Assert.InRange(flexible.Vertices.Max(vertex => MathF.Abs(vertex.Position.X)), 0.49f, 0.51f);
        Assert.InRange(flexible.Vertices.Max(vertex => MathF.Abs(vertex.Position.Z)), 0.49f, 0.51f);
    }

    [Fact]
    public void PrimitiveProfilesMatchViewerBoundingExtents()
    {
        var sphere = BuildObjectMesh(new WorldPrimitiveParameters { PathCurve = 0x20, ProfileCurve = 0x05 });
        Assert.InRange(sphere.Vertices.Max(vertex => MathF.Abs(vertex.Position.X)), 0.45f, 0.55f);
        Assert.InRange(sphere.Vertices.Max(vertex => MathF.Abs(vertex.Position.Y)), 0.45f, 0.55f);
        Assert.InRange(sphere.Vertices.Max(vertex => MathF.Abs(vertex.Position.Z)), 0.45f, 0.55f);

        var square = BuildObjectMesh(new WorldPrimitiveParameters { PathCurve = 0x10, ProfileCurve = 0x01 });
        Assert.InRange(square.Vertices.Max(vertex => MathF.Abs(vertex.Position.X)), 0.49f, 0.51f);
        Assert.InRange(square.Vertices.Max(vertex => MathF.Abs(vertex.Position.Z)), 0.49f, 0.51f);

        var triangle = BuildObjectMesh(new WorldPrimitiveParameters { PathCurve = 0x10, ProfileCurve = 0x02 });
        Assert.InRange(triangle.Vertices.Max(vertex => vertex.Position.X), 0.49f, 0.51f);
        Assert.InRange(triangle.Vertices.Min(vertex => vertex.Position.X), -0.26f, -0.24f);
        Assert.InRange(triangle.Vertices.Max(vertex => MathF.Abs(vertex.Position.Z)), 0.42f, 0.45f);
    }

    [Fact]
    public void PrimSideFacesPointOutwardAndWindWithTheirNormals()
    {
        var box = BuildObjectMesh(new WorldPrimitiveParameters());
        Assert.All(
            box.Vertices.Where(vertex => vertex.Position.LengthSquared() > 0.01f),
            vertex => Assert.True(
                Vector3.Dot(Vector3.Normalize(vertex.Position), vertex.Normal) > 0.1f,
                $"Inward box normal {vertex.Normal} at {vertex.Position}"));
        AssertTriangleWindingMatchesNormals(box);

        var sphere = BuildObjectMesh(new WorldPrimitiveParameters { PathCurve = 0x20, ProfileCurve = 0x05 });
        Assert.All(
            sphere.Vertices.Where(vertex => vertex.Position.LengthSquared() > 0.01f),
            vertex => Assert.True(
                Vector3.Dot(Vector3.Normalize(vertex.Position), vertex.Normal) > 0.1f,
                $"Inward sphere normal {vertex.Normal} at {vertex.Position}"));
        AssertTriangleWindingMatchesNormals(sphere);
    }

    private static void AssertTriangleWindingMatchesNormals(WorldMesh mesh)
    {
        for (var index = 0; index + 2 < mesh.Indices.Length; index += 3)
        {
            var a = mesh.Vertices[mesh.Indices[index]];
            var b = mesh.Vertices[mesh.Indices[index + 1]];
            var c = mesh.Vertices[mesh.Indices[index + 2]];
            var cross = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
            if (cross.LengthSquared() < 0.000001f)
            {
                continue;
            }

            Assert.True(
                Vector3.Dot(cross, a.Normal + b.Normal + c.Normal) > 0,
                $"Triangle {index / 3} winds against its normals.");
        }
    }

    [Fact]
    public void PrimMaterialFacesFollowTheViewerFaceOrder()
    {
        // Slot 0 is the terrain material, so an object's faces start at 1.
        Assert.Equal(
            new[] { 1, 2, 3, 4, 5, 6 },
            BuildObjectMeshWithSixFaces(new WorldPrimitiveParameters()));
        Assert.Equal(
            new[] { 1, 2, 3 },
            BuildObjectMeshWithSixFaces(new WorldPrimitiveParameters { ProfileCurve = 0x00 }));
    }

    [Fact]
    public void TextureEntryRotationDecodesAsAFullTurnFraction()
    {
        // llprimitive.cpp packs rotation / 2pi with factor 0x8000.
        Assert.Equal(MathF.PI / 2f, WorldSurfaceMaterial.DecodeTextureEntryRotation(0x2000), 3);
        Assert.Equal(-MathF.Tau, WorldSurfaceMaterial.DecodeTextureEntryRotation(short.MinValue), 3);
        Assert.Equal(0f, WorldSurfaceMaterial.DecodeTextureEntryRotation(0), 3);
    }

    [Fact]
    public void SurfaceToTextureMatchesTheViewerPickTransform()
    {
        // With the default texture entry the surface coordinate (llDetectedTouchST) and the texture
        // coordinate (llDetectedTouchUV) are the same bottom-left-origin value.
        var identity = new WorldSurfaceMaterial();
        Assert.Equal(new Vector2(0.25f, 0.75f), identity.SurfaceToTexture(new Vector2(0.25f, 0.75f)));

        // Legacy transforms recenter on (0.5, 0.5): s' = (s - 0.5) * scale + 0.5 + offset.
        var scaled = new WorldSurfaceMaterial
        {
            TextureScale = new Vector2(2, 2),
            TextureOffset = new Vector2(0.1f, 0.2f),
        };
        var scaledUv = scaled.SurfaceToTexture(new Vector2(0.25f, 0.75f));
        Assert.True(Vector2.Distance(new Vector2(0.1f, 1.2f), scaledUv) < 0.001f, $"scaled uv was {scaledUv}");

        // A clockwise quarter turn (positive TE rotation) moves the face's bottom-left corner to the
        // texture's top-left corner.
        var rotated = new WorldSurfaceMaterial { TextureRotation = MathF.PI / 2 };
        var rotatedBottomLeft = rotated.SurfaceToTexture(Vector2.Zero);
        Assert.True(Vector2.Distance(new Vector2(0, 1), rotatedBottomLeft) < 0.001f, $"rotated uv was {rotatedBottomLeft}");
    }

    [Fact]
    public void LegacyTextureTransformPivotsOnTheTextureCenter()
    {
        var scaleOnly = WorldSurfaceMaterial.CenterLegacyTextureTransform(
            new Vector2(2, 2),
            Vector2.Zero,
            0);
        Assert.Equal(new Vector2(2, 2), scaleOnly.Scale);
        Assert.True(Vector2.Distance(new Vector2(-0.5f, -0.5f), scaleOnly.Offset) < 0.001f);
        Assert.Equal(0f, scaleOnly.Rotation, 3);

        var rotated = WorldSurfaceMaterial.CenterLegacyTextureTransform(
            Vector2.One,
            Vector2.Zero,
            MathF.PI / 2);
        // The viewer rotates clockwise; the shader applies the equivalent counter-clockwise angle.
        Assert.Equal(-MathF.PI / 2, rotated.Rotation, 3);
        Assert.True(Vector2.Distance(new Vector2(0, 1), rotated.Offset) < 0.001f);

        var legacy = new WorldSurfaceMaterial
        {
            TextureScale = new Vector2(2, 2),
            TextureRotation = 0.3f,
        };
        Assert.Equal(-0.3f, legacy.GetShaderTextureTransform().Rotation, 3);

        var gltf = legacy with { UsesCenteredTextureTransform = false };
        Assert.Equal(legacy.TextureOffset, gltf.GetShaderTextureTransform().Offset);
        Assert.Equal(legacy.TextureRotation, gltf.GetShaderTextureTransform().Rotation);
    }

    [Fact]
    public void ProfileCutUvsFollowThePathInsteadOfRepeatingPerQuad()
    {
        var scene = new WorldScene();
        var materials = Enumerable.Range(0, 7)
            .Select(_ => new WorldSurfaceMaterial { TextureId = Guid.NewGuid() })
            .ToArray();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            // A box cut to its last three sides (profile begin 0.25) has an open profile: top cap 0,
            // sides 1-3, bottom cap 4, then the profile-begin and profile-end cut faces 5 and 6.
            Parameters = new WorldPrimitiveParameters { ProfileBegin = 12500 },
            FaceMaterials = materials,
        });
        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        var cutFaces = new[] { 5, 6 };
        var cutUvs = mesh.Vertices
            .Where(vertex => cutFaces.Contains(mesh.MaterialFaceIndices[vertex.MaterialSlot]))
            .Select(vertex => vertex.TextureCoordinate)
            .ToArray();
        Assert.NotEmpty(cutUvs);
        Assert.All(cutUvs, uv => Assert.True(uv.X is 0f or 1f, $"Cut U left 0..1: {uv}"));
        Assert.Contains(cutUvs, uv => uv.Y > 0.01f && uv.Y < 0.99f);
    }

    [Fact]
    public void BoxCapUvsUseTheProfilePointMapping()
    {
        var scene = new WorldScene();
        var materials = Enumerable.Range(0, 6)
            .Select(_ => new WorldSurfaceMaterial { TextureId = Guid.NewGuid() })
            .ToArray();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            Parameters = new WorldPrimitiveParameters(),
            FaceMaterials = materials,
        });
        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        foreach (var materialSlot in new[] { 1, 6 })
        {
            var uvs = mesh.Vertices
                .Where(vertex => vertex.MaterialSlot == materialSlot)
                .Select(vertex => vertex.TextureCoordinate)
                .ToArray();
            Assert.NotEmpty(uvs);
            foreach (var corner in new[]
            {
                new Vector2(0, 0),
                new Vector2(1, 0),
                new Vector2(1, 1),
                new Vector2(0, 1),
            })
            {
                Assert.Contains(uvs, uv => Vector2.Distance(uv, corner) < 0.001f);
            }
        }
    }

    private static int[] BuildObjectMeshWithSixFaces(WorldPrimitiveParameters parameters)
    {
        var scene = new WorldScene();
        var materials = Enumerable.Range(0, 6)
            .Select(_ => new WorldSurfaceMaterial { TextureId = Guid.NewGuid() })
            .ToArray();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            Parameters = parameters,
            FaceMaterials = materials,
        });
        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);
        return mesh.Vertices
            .Select(vertex => vertex.MaterialSlot)
            .Distinct()
            .OrderBy(slot => slot)
            .ToArray();
    }

    [Fact]
    public void HollowVolumeAddsInnerWallGeometry()
    {
        var solid = BuildObjectMesh(new WorldPrimitiveParameters());
        var hollow = BuildObjectMesh(new WorldPrimitiveParameters
        {
            ProfileCurve = 0x21,
            ProfileHollow = 20000,
        });

        Assert.True(hollow.Indices.Length > solid.Indices.Length);
        Assert.All(hollow.Vertices, vertex => Assert.True(IsFinite(vertex.Position)));
    }

    [Fact]
    public void LegacyVolumeParametersChangeGeneratedGeometry()
    {
        var baseline = MeshSignature(BuildObjectMesh(new WorldPrimitiveParameters()));
        WorldPrimitiveParameters[] variants =
        [
            new() { ProfileCurve = 0x00 },
            new() { ProfileCurve = 0x03 },
            new() { ProfileBegin = 5000, ProfileEnd = 7000 },
            new() { PathBegin = 4000, PathEnd = 6000 },
            new() { ProfileCurve = 0x11, ProfileHollow = 15000 },
            new() { PathScaleX = 150, PathScaleY = 130 },
            new() { PathTwistBegin = -20, PathTwist = 60 },
            // Taper only applies to circular paths; line paths ignore it in LLPath::genNGon.
            new() { PathCurve = 0x20, ProfileCurve = 0x05, PathTaperX = 35, PathTaperY = -20 },
            new() { PathShearX = 25, PathShearY = 15 },
            new()
            {
                PathCurve = 0x20,
                PathRadiusOffset = 20,
                PathRevolutions = 40,
                PathSkew = 25,
            },
        ];

        foreach (var parameters in variants)
        {
            var mesh = BuildObjectMesh(parameters);

            Assert.NotEmpty(mesh.Indices);
            Assert.All(mesh.Vertices, vertex => Assert.True(IsFinite(vertex.Position)));
            Assert.NotEqual(baseline, MeshSignature(mesh));
        }
    }

    [Fact]
    public void TerrainUsesNeutralVertexColorTwelveMetreUvsAndUpNormals()
    {
        var scene = new WorldScene();
        var heights = Enumerable.Repeat(20f, 16 * 16).ToArray();
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 16, heights));

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 64);

        Assert.NotEmpty(mesh.Vertices);
        Assert.All(mesh.Vertices, vertex => Assert.Equal(Vector4.One, vertex.Color));
        Assert.Contains(mesh.Vertices, vertex => Math.Abs(vertex.TextureCoordinate.X - 1f / 12f) < 0.0001f);
        Assert.All(mesh.Vertices, vertex => Assert.InRange(vertex.TextureCoordinate.Y, 0f, 16f / 12f));
        var terrainNormal = mesh.Vertices[0].Normal;
        Assert.InRange(terrainNormal.Y, 0.999f, 1.001f);
    }

    [Fact]
    public void TerrainGeometryCacheReplaysUnchangedPatches()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 16, Enumerable.Repeat(20f, 16 * 16).ToArray()));
        var cache = new WorldTerrainGeometryCache();

        var first = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 64, terrainCache: cache);
        var second = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 64, terrainCache: cache);

        Assert.Equal(1, cache.Misses);
        Assert.Equal(1, cache.Hits);
        Assert.Equal(first.Vertices.Length, second.Vertices.Length);
        Assert.Equal(first.Indices, second.Indices);
        Assert.Equal(MeshSignature(first), MeshSignature(second));
    }

    [Fact]
    public void BoxTrianglesUseFrontFacingWinding()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(new Guid("66666666-6666-6666-6666-666666666666"), Vector3.Zero));
        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        for (var index = 0; index < mesh.Indices.Length; index += 3)
        {
            var a = mesh.Vertices[mesh.Indices[index]];
            var b = mesh.Vertices[mesh.Indices[index + 1]];
            var c = mesh.Vertices[mesh.Indices[index + 2]];
            var faceNormal = Vector3.Normalize(Vector3.Cross(b.Position - a.Position, c.Position - a.Position));

            Assert.True(Vector3.Dot(faceNormal, a.Normal) > 0.99f);
        }
    }

    [Fact]
    public void LegacyVolumeBuildsDistinctFaceMaterialBatchesAndSortsBlendLast()
    {
        var materials = Enumerable
            .Range(0, 6)
            .Select(index => new WorldSurfaceMaterial
            {
                TextureId = new Guid(index + 1, 0, 0, new byte[8]),
                Color = new Vector4(index / 6f, 0.5f, 1, index == 2 ? 0.5f : 1),
                TextureScale = new Vector2(index + 1, index + 2),
                TextureOffset = new Vector2(index * 0.1f),
                TextureRotation = index * 0.2f,
                Fullbright = index == 1,
                Glow = index == 3 ? 0.4f : 0,
                Shiny = index == 4 ? (byte)3 : (byte)0,
                Bump = index == 5 ? (byte)2 : (byte)0,
                AlphaMode = index == 2 ? WorldAlphaMode.Blend : WorldAlphaMode.Opaque,
            })
            .ToArray();
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with { FaceMaterials = materials });

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        Assert.Equal(6, mesh.Batches.Count);
        Assert.Equal(WorldAlphaMode.Blend, mesh.Batches[^1].Material.AlphaMode);
        Assert.Contains(mesh.Batches, batch => batch.Material.Fullbright);
        Assert.Contains(mesh.Batches, batch => batch.Material.Glow > 0);
        Assert.Contains(mesh.Batches, batch => batch.Material.Shiny == 3);
        Assert.Contains(mesh.Batches, batch => batch.Material.UsesUnsupportedBumpPlaceholder);
        Assert.All(mesh.Vertices, vertex =>
        {
            // Every eligible face, blended or not, bakes its legacy transform into UV0 and keeps
            // the authored surface coordinate in UV1.
            Assert.InRange(vertex.MaterialSlot, 0, mesh.MaterialFaceIndices.Count - 1);
            var face = mesh.MaterialFaceIndices[vertex.MaterialSlot];
            Assert.InRange(face, 0, materials.Length - 1);
            var coordinate = vertex.TextureCoordinate1;
            // Flat profile sides reset U per side; caps map the profile point (x + 0.5, y + 0.5), whose
            // corners land within a float epsilon of 0 and 1 as in the official viewer.
            Assert.InRange(coordinate.X, -1e-5f, 1 + 1e-5f);
            Assert.InRange(coordinate.Y, -1e-5f, 1 + 1e-5f);
        });
    }

    [Fact]
    public void TransparencySortsBackToFrontWithoutSplittingOpaqueBatch()
    {
        var opaque = new WorldSurfaceMaterial { TextureId = Guid.NewGuid() };
        var blend = opaque with { AlphaMode = WorldAlphaMode.Blend, Color = new Vector4(1, 1, 1, 0.5f) };
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(1, 0, 0)) with { LocalId = 1, FaceMaterials = [opaque] });
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(2, 0, 0)) with { LocalId = 2, FaceMaterials = [opaque] });
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(4, 0, 0)) with { LocalId = 3, FaceMaterials = [blend] });
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(8, 0, 0)) with { LocalId = 4, FaceMaterials = [blend] });

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 20);

        Assert.Equal(3, mesh.Batches.Count);
        Assert.Equal(WorldAlphaMode.Opaque, mesh.Batches[0].Material.AlphaMode);
        Assert.Equal(WorldAlphaMode.Blend, mesh.Batches[1].Material.AlphaMode);
        Assert.Equal(WorldAlphaMode.Blend, mesh.Batches[2].Material.AlphaMode);
        Assert.True(mesh.Batches[1].SortCenter.X > mesh.Batches[2].SortCenter.X);
    }

    private static WorldTextureAsset CreateAlphaTexture(Guid id, Func<int, int, byte> alpha)
    {
        const int Size = 8;
        var rgba = new byte[Size * Size * 4];
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var offset = ((y * Size) + x) * 4;
                rgba[offset] = rgba[offset + 1] = rgba[offset + 2] = 200;
                rgba[offset + 3] = alpha(x, y);
            }
        }

        var hasAlpha = Enumerable.Range(0, Size * Size).Any(pixel => rgba[(pixel * 4) + 3] < 254);
        return new WorldTextureAsset(id, Size, Size, rgba, hasAlpha);
    }

    [Fact]
    public void BinaryAlphaTextureRendersAlphaTestedAndSoftAlphaBlends()
    {
        var maskId = Guid.NewGuid();
        var softId = Guid.NewGuid();
        var glowingId = Guid.NewGuid();
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            LocalId = 1,
            FaceMaterials = [new WorldSurfaceMaterial { TextureId = maskId }],
        });
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(3, 0, 0)) with
        {
            LocalId = 2,
            FaceMaterials = [new WorldSurfaceMaterial { TextureId = softId }],
        });
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(6, 0, 0)) with
        {
            LocalId = 3,
            // Glowing faces never auto-mask (LLFace::canRenderAsMask).
            FaceMaterials = [new WorldSurfaceMaterial { TextureId = glowingId, Glow = 0.2f }],
        });
        var generation = scene.Capture().Generation;
        // 2x2-coherent cut-out alpha: a 1-bit mask. A smooth ramp is mid-range alpha.
        Assert.True(scene.ApplyTexture(generation, CreateAlphaTexture(maskId, (x, _) => x < 4 ? (byte)0 : (byte)255)));
        Assert.True(scene.ApplyTexture(generation, CreateAlphaTexture(softId, (x, _) => (byte)(x * 32))));
        Assert.True(scene.ApplyTexture(generation, CreateAlphaTexture(glowingId, (x, _) => x < 4 ? (byte)0 : (byte)255)));

        foreach (var filter in new[] { WorldGeometryFilter.Static, WorldGeometryFilter.All })
        {
            var mesh = WorldMeshBuilder.Build(
                scene.Capture(),
                Vector3.Zero,
                64,
                includeAvatars: false,
                geometryFilter: filter,
                staticCellCache: filter == WorldGeometryFilter.Static ? new WorldStaticCellCache() : null);
            var batches = filter == WorldGeometryFilter.Static
                ? mesh.StaticCells.SelectMany(cell => cell.LocalBatches).ToList()
                : mesh.Batches.ToList();

            var masked = Assert.Single(batches, batch => batch.Material.TextureId == maskId);
            Assert.Equal(WorldAlphaMode.Mask, masked.Material.AlphaMode);
            Assert.Equal(WorldSurfaceMaterial.AutoAlphaMaskCutoff, masked.Material.AlphaCutoff);
            Assert.Equal(WorldAlphaMode.Blend, Assert.Single(batches, batch => batch.Material.TextureId == softId).Material.AlphaMode);
            Assert.Equal(WorldAlphaMode.Blend, Assert.Single(batches, batch => batch.Material.TextureId == glowingId).Material.AlphaMode);
        }
    }

    [Fact]
    public void AlphaMaskVerdictChangeAdvancesTheTextureAlphaRevision()
    {
        var textureId = Guid.NewGuid();
        var scene = new WorldScene();
        var generation = scene.Capture().Generation;
        Assert.True(scene.ApplyTexture(generation, CreateAlphaTexture(textureId, (x, _) => x < 4 ? (byte)0 : (byte)255)));
        var maskRevision = scene.Capture().TextureAlphaRevision;

        // Still HasAlpha, but no longer 1-bit: the face moves from the alpha-tested to the blend pass.
        Assert.True(scene.ApplyTexture(generation, CreateAlphaTexture(textureId, (x, _) => (byte)(x * 32))));

        Assert.True(scene.Capture().TextureAlphaRevision > maskRevision);
    }

    [Fact]
    public void AutoAlphaMaskHonoursTheFaceAndCallerGates()
    {
        var texture = CreateAlphaTexture(Guid.NewGuid(), (x, _) => x < 4 ? (byte)0 : (byte)255);
        var material = new WorldSurfaceMaterial { TextureId = texture.Id };

        Assert.True(texture.IsAlphaMask);
        Assert.Same(material.WithAutoAlphaMask(), material.ResolveTextureAlpha(texture, allowAutoMask: true));
        // Rigged/HUD callers do not opt in; neither do faces with face alpha, PBR or a legacy material.
        Assert.Equal(WorldAlphaMode.Blend, material.ResolveTextureAlpha(texture).AlphaMode);
        Assert.Equal(WorldAlphaMode.Blend, (material with { Color = new Vector4(1, 1, 1, 0.99f) }).ResolveTextureAlpha(texture, true).AlphaMode);
        Assert.Equal(WorldAlphaMode.Blend, (material with { PbrMaterialId = Guid.NewGuid() }).ResolveTextureAlpha(texture, true).AlphaMode);
        Assert.Equal(WorldAlphaMode.Blend, (material with { LegacyMaterialId = Guid.NewGuid() }).ResolveTextureAlpha(texture, true).AlphaMode);
        // The verdict survives the RGBA release WorldScene performs once the BC payload is resident.
        Assert.True((texture with { Rgba = [] }).IsAlphaMask);
    }

    [Fact]
    public void DecodedTextureAlphaPromotesOpaqueMaterialToBlend()
    {
        var textureId = Guid.NewGuid();
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            FaceMaterials = [new WorldSurfaceMaterial { TextureId = textureId }],
        });
        var generation = scene.Capture().Generation;
        Assert.True(scene.ApplyTexture(generation, new WorldTextureAsset(textureId, 1, 1, [255, 255, 255, 64], true)));

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        Assert.Equal(WorldAlphaMode.Blend, Assert.Single(mesh.Batches).Material.AlphaMode);
    }

    [Fact]
    public void ReleasedTextureStillCountsItsCompressedPayload()
    {
        using var compressedUploads = EnableCompressedUploads();
        var scene = new WorldScene();
        var textureId = Guid.NewGuid();
        var compressed = new WorldCompressedTexture(
            WorldTextureCompression.Bc1,
            16,
            16,
            [new byte[128], new byte[32]]);
        var asset = new WorldTextureAsset(textureId, 16, 16, new byte[16 * 16 * 4], false)
        {
            Compressed = compressed,
        };

        scene.ApplyTexture(asset);
        // ApplyTexture releases the CPU pixels eagerly, but the BC payload stays resident for a later
        // re-upload, so it must still count against the cache budget; otherwise released textures
        // look free and the cache over-retains.
        Assert.Equal(compressed.ByteCount, scene.TextureBytes);
        Assert.Equal(compressed.ByteCount, scene.TextureCompressedBytes);
        Assert.Equal(1, scene.ReleasedTexturePixels);
        Assert.False(scene.ReleaseTexturePixels(textureId));
    }

    [Fact]
    public void TexturesAppliedBeforeTheContextReleaseTheirPixelsOnceBcIsConfirmed()
    {
        var previous = WorldTextureCompressionSupport.BcAvailable;
        try
        {
            // Login streams textures before the world view creates its GL context, so BC is not yet known.
            WorldTextureCompressionSupport.BcAvailable = false;
            var scene = new WorldScene();
            var opaqueId = Guid.NewGuid();
            var maskId = Guid.NewGuid();
            var compressed = new WorldCompressedTexture(WorldTextureCompression.Bc3, 8, 8, [new byte[64]]);
            scene.ApplyTexture(new WorldTextureAsset(opaqueId, 8, 8, new byte[8 * 8 * 4], false) { Compressed = compressed });
            scene.ApplyTexture(CreateAlphaTexture(maskId, (x, _) => x < 4 ? (byte)0 : (byte)255) with { Compressed = compressed });
            Assert.Equal(0, scene.ReleasedTexturePixels);
            Assert.Equal(0, scene.ReleaseCompressedTexturePixels());

            WorldTextureCompressionSupport.BcAvailable = true;
            Assert.Equal(2, scene.ReleaseCompressedTexturePixels());

            // Only the BC payloads plus the 2-byte packed pick mask remain (the RGBA was 2 x 256 bytes).
            Assert.Equal((2 * compressed.ByteCount) + 2, scene.TextureBytes);
            Assert.True(scene.TryGetTexture(maskId, out var mask));
            Assert.NotNull(mask);
            Assert.Empty(mask.Rgba);
            // The official 1-bit verdict and the pick mask survive the pixel release.
            Assert.True(mask.IsAlphaMask);
            Assert.NotNull(mask.PickAlphaMask);
            Assert.Equal(0, scene.ReleaseCompressedTexturePixels());
        }
        finally
        {
            WorldTextureCompressionSupport.BcAvailable = previous;
        }
    }

    [Fact]
    public void CompressedAlphaTextureKeepsAPackedPickMask()
    {
        using var compressedUploads = EnableCompressedUploads();
        var scene = new WorldScene();
        var textureId = Guid.NewGuid();
        // 32x1, every second texel has a bit: 18 is transparent and in the second mask byte; 5 is transparent and not sampled.
        var rgba = Enumerable.Repeat(byte.MaxValue, 32 * 4).ToArray();
        rgba[(18 * 4) + 3] = 0;
        rgba[(5 * 4) + 3] = 0;
        scene.ApplyTexture(new WorldTextureAsset(textureId, 32, 1, rgba, HasAlpha: true)
        {
            Compressed = new WorldCompressedTexture(
                WorldTextureCompression.Bc1,
                32,
                1,
                new byte[][] { new byte[32] }),
        });

        Assert.True(scene.TryGetTexture(textureId, out var texture));
        Assert.NotNull(texture);
        Assert.Empty(texture.Rgba);
        Assert.Null(texture.MipLevels);
        Assert.NotNull(texture.PickAlphaMask);
        Assert.True(texture.IsPickAlphaVisible(0, 0));
        Assert.True(texture.IsPickAlphaVisible(5, 0));
        Assert.True(texture.IsPickAlphaVisible(17, 0));
        Assert.False(texture.IsPickAlphaVisible(18, 0));
        Assert.False(texture.IsPickAlphaVisible(19, 0));
        Assert.True(texture.IsPickAlphaVisible(31, 0));
        Assert.Equal(2, texture.PickAlphaMask!.Length);
    }

    [Theory]
    [InlineData(64, 32)]
    [InlineData(7, 5)]
    [InlineData(1, 9)]
    public void PickMasksFromPixelsAndFromOlderCacheEntriesAgree(int width, int height)
    {
        var random = new Random(width * 31 + height);
        var rgba = new byte[width * height * 4];
        random.NextBytes(rgba);
        var full = new byte[((width * height) + 7) >> 3];
        for (var texel = 0; texel < width * height; texel++)
        {
            if (rgba[(texel * 4) + 3] > 32)
            {
                full[texel >> 3] |= (byte)(1 << (texel & 7));
            }
        }

        var mask = WorldTextureAsset.BuildPickAlphaMask(width, height, rgba)!;
        Assert.Equal(mask, WorldTextureAsset.HalvePickMask(full, width, height));

        // The answer is the same with the pixels and with only the mask.
        var pixels = new WorldTextureAsset(Guid.NewGuid(), width, height, rgba, true);
        var masked = new WorldTextureAsset(Guid.NewGuid(), width, height, [], true) { PickAlphaMask = mask };
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                Assert.Equal(rgba[((((y / 2 * 2) * width) + (x / 2 * 2)) * 4) + 3] > 32, masked.IsPickAlphaVisible(x, y));
                Assert.Equal(pixels.IsPickAlphaVisible(x, y), masked.IsPickAlphaVisible(x, y));
            }
        }
    }

    [Fact]
    public void TextureApplyRejectsStaleSceneGeneration()
    {
        var scene = new WorldScene();
        var oldGeneration = scene.Capture().Generation;
        scene.Clear();

        var accepted = scene.ApplyTexture(oldGeneration, new WorldTextureAsset(Guid.NewGuid(), 1, 1, [0, 0, 0, 255], false));

        Assert.False(accepted);
        Assert.Empty(scene.Capture().Textures);
    }

    [Fact]
    public void SceneTextureStorageEvictsOldestEntryAtItsBound()
    {
        var scene = new WorldScene();
        var generation = scene.Capture().Generation;
        var ids = Enumerable.Range(0, WorldScene.MaximumTextureCount + 1).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in ids)
        {
            Assert.True(scene.ApplyTexture(generation, new WorldTextureAsset(id, 1, 1, [0, 0, 0, 255], false)));
        }

        var textures = scene.Capture().Textures;

        Assert.Equal(WorldScene.MaximumTextureCount, textures.Count);
        Assert.DoesNotContain(ids[0], textures.Keys);
        Assert.Contains(ids[^1], textures.Keys);
    }

    [Fact]
    public void CoincidentIdenticalBlendedPrimsBuildOnceWithStackedAlpha()
    {
        var material = new WorldSurfaceMaterial
        {
            Color = new Vector4(1, 0, 0, 0.5f),
            AlphaMode = WorldAlphaMode.Blend,
        };
        var scene = new WorldScene();
        for (var index = 0; index < 4; index++)
        {
            scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
            {
                LocalId = (uint)(2 + index),
                FaceMaterials = [material],
            });
        }

        var mesh = WorldMeshBuilder.Build(scene.Capture(), new Vector3(0, 8, 0), 64);

        var batch = Assert.Single(mesh.Batches);
        Assert.Equal(0.9375f, batch.Material.Color.W, 3);

        var singleScene = new WorldScene();
        singleScene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            LocalId = 2,
            FaceMaterials = [material],
        });
        var single = WorldMeshBuilder.Build(singleScene.Capture(), new Vector3(0, 8, 0), 64);
        Assert.Equal(single.Indices.Length, mesh.Indices.Length);
    }

    [Fact]
    public void PrimsThatShareAPositionButDifferAreAllBuilt()
    {
        // Duplicate counting compares positions first; a shared position alone must not merge two prims, and an
        // identical prim somewhere else is not a copy.
        var red = new WorldSurfaceMaterial { Color = new Vector4(1, 0, 0, 0.5f), AlphaMode = WorldAlphaMode.Blend };
        var blue = new WorldSurfaceMaterial { Color = new Vector4(0, 0, 1, 0.5f), AlphaMode = WorldAlphaMode.Blend };
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with { LocalId = 2, FaceMaterials = [red] });
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with { LocalId = 3, FaceMaterials = [red] });
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with { LocalId = 4, FaceMaterials = [blue] });
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(4, 0, 0)) with { LocalId = 5, FaceMaterials = [red] });

        var mesh = WorldMeshBuilder.Build(scene.Capture(), new Vector3(0, 8, 0), 64);

        var singleScene = new WorldScene();
        singleScene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with { LocalId = 2, FaceMaterials = [red] });
        var single = WorldMeshBuilder.Build(singleScene.Capture(), new Vector3(0, 8, 0), 64);
        Assert.Equal(single.Indices.Length * 3, mesh.Indices.Length);
        var colors = mesh.Batches.Select(batch => batch.Material.Color).OrderBy(color => color.X).ThenBy(color => color.W).ToArray();
        Assert.Equal(
            [new Vector4(0, 0, 1, 0.5f), new Vector4(1, 0, 0, 0.5f), new Vector4(1, 0, 0, 0.75f)],
            colors);
    }

    [Fact]
    public void RetainedTexturesSurviveEviction()
    {
        var scene = new WorldScene();
        var generation = scene.Capture().Generation;
        var retainedId = Guid.NewGuid();
        scene.ApplyTexture(generation, new WorldTextureAsset(retainedId, 1, 1, [0, 0, 0, 255], false)
        {
            Retain = true,
        });
        var ids = Enumerable.Range(0, WorldScene.MaximumTextureCount).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in ids)
        {
            scene.ApplyTexture(generation, new WorldTextureAsset(id, 1, 1, [0, 0, 0, 255], false));
        }

        var textures = scene.Capture().Textures;

        Assert.Equal(WorldScene.MaximumTextureCount, textures.Count);
        Assert.Contains(retainedId, textures.Keys);
        Assert.DoesNotContain(ids[0], textures.Keys);
    }

    [Fact]
    public void MeshBuilderSeparatesProjectedSpotlightsFromPointLights()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(4, 0, 0)) with
        {
            Light = new WorldLocalLight(new Vector3(1, 0.5f, 0.25f), 12, 0, 0.5f),
            LightImage = new WorldLightImageParameters(Guid.NewGuid(), new Vector3(MathF.PI / 2, 0, 0.25f)),
        });

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 32);
        var spot = Assert.Single(mesh.SpotLights);

        Assert.Empty(mesh.Lights);
        Assert.InRange(spot.CosineOuter, 0.69f, 0.72f);
        Assert.Equal(0.25f, spot.Ambiance);
        Assert.Equal(SecondLifeCoordinates.ToRenderDirection(-Vector3.UnitZ), spot.Direction);
    }

    [Fact]
    public void ProjectorWithoutATextureIsAPointLight()
    {
        // LLLightImageParams::isLightSpotlight requires a projector texture.
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(4, 0, 0)) with
        {
            Light = new WorldLocalLight(new Vector3(1, 1, 1), 12, 0, 0.5f),
            LightImage = new WorldLightImageParameters(Guid.Empty, new Vector3(MathF.PI / 2, 0, 0.25f)),
        });

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 32);

        Assert.Empty(mesh.SpotLights);
        Assert.Single(mesh.Lights);
    }

    [Fact]
    public void SpotLightUsesTheOfficialProjectorFrustum()
    {
        // setupSpotLight: unit prim, fov 90 degrees -> pull-back 0.5, near 0.5, far 1.5*r + 0.5 - 1.
        var light = new WorldLocalLight(new Vector3(1, 1, 1), 10, 0, 0.5f);
        var image = new WorldLightImageParameters(Guid.NewGuid(), new Vector3(MathF.PI / 2, 0, 0));
        var spot = WorldMeshBuilder.CreateSpotLight(new Vector3(10, 10, 10), Matrix4x4.Identity, light, image);

        Assert.Equal(14.5f - 0.5f, spot.ProjectorRange, 3);
        // The centre of the near plane (half a metre along the beam) projects to the middle of the texture.
        var nearCenter = SecondLifeCoordinates.ToRenderPosition(new Vector3(10, 10, 10)) + spot.Direction * 0.5f;
        var projected = Vector4.Transform(new Vector4(nearCenter, 1f), spot.ProjectorMatrix);
        Assert.Equal(0.5f, projected.X / projected.W, 3);
        Assert.Equal(0.5f, projected.Y / projected.W, 3);
        // A point outside the 90 degree frustum at the near plane falls outside [0, 1].
        var right = SecondLifeCoordinates.ToRenderDirection(Vector3.UnitX);
        var outside = Vector4.Transform(new Vector4(nearCenter + right * 0.75f, 1f), spot.ProjectorMatrix);
        Assert.True(outside.X / outside.W > 1f || outside.X / outside.W < 0f);
    }

    [Fact]
    public void MeshBuilderKeepsTheFourNearestReflectionProbes()
    {
        var scene = new WorldScene();
        for (var index = 0; index < 7; index++)
        {
            scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(index * 2, 0, 0)) with
            {
                LocalId = (uint)(index + 1),
                ReflectionProbe = new WorldReflectionProbeParameters(0.25f * index, 32, 1),
            });
        }

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 64);

        Assert.Equal(4, mesh.ReflectionProbes.Count);
        Assert.Equal(0f, mesh.ReflectionProbes[0].Ambiance);
        Assert.Equal(0.75f, mesh.ReflectionProbes[^1].Ambiance);
        Assert.Equal(SecondLifeCoordinates.ToRenderPosition(new Vector3(6, 0, 0)), mesh.ReflectionProbes[^1].Position);
        Assert.True(mesh.ReflectionProbes[0].IsBox);
        Assert.Equal(new Vector3(0.5f), mesh.ReflectionProbes[0].Extents);
    }

    [Fact]
    public void WaterHeightAddsABlendedDoubleSidedPlane()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 16, new float[16 * 16]));
        scene.SetWaterHeight(20);

        var mesh = WorldMeshBuilder.Build(scene.Capture(), new Vector3(8, 8, 5), 32);
        var water = Assert.Single(mesh.Batches, batch => batch.Material.DoubleSided == true);

        Assert.Equal(WorldAlphaMode.Blend, water.Material.AlphaMode);
        Assert.InRange(water.Material.Color.W, 0.6f, 0.7f);
        Assert.Contains(mesh.Vertices, vertex => Math.Abs(vertex.Position.Y - 20) < 0.001f);

        scene.SetWaterHeight(null);
        Assert.DoesNotContain(WorldMeshBuilder.Build(scene.Capture(), new Vector3(8, 8, 5), 32).Batches,
            batch => batch.Material.DoubleSided == true);
    }

    [Fact]
    public void WaterBodiesRenderEachRegionAtItsOwnHeight()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 16, new float[16 * 16]));
        scene.SetWaterHeight(20);
        scene.SetWaterBodies(
        [
            new WorldWaterBody(20, 0, 0, 256, 256),
            new WorldWaterBody(25, -256, 0, 0, 256),
        ]);

        var mesh = WorldMeshBuilder.Build(scene.Capture(), new Vector3(8, 8, 5), 32);
        Assert.Contains(mesh.Vertices, vertex => Math.Abs(vertex.Position.Y - 20) < 0.001f);
        Assert.Contains(mesh.Vertices, vertex => Math.Abs(vertex.Position.Y - 25) < 0.001f);

        // Without connected bodies the camera-range fallback uses the agent region's height only, which
        // keeps the fixture and pre-neighbour path on the single-plane behavior.
        scene.SetWaterBodies([]);
        var fallback = WorldMeshBuilder.Build(scene.Capture(), new Vector3(8, 8, 5), 32);
        Assert.Contains(fallback.Vertices, vertex => Math.Abs(vertex.Position.Y - 20) < 0.001f);
        Assert.DoesNotContain(fallback.Vertices, vertex => Math.Abs(vertex.Position.Y - 25) < 0.001f);
    }

    [Fact]
    public void TerrainPatchesUseTheirRegionsMaterial()
    {
        var scene = new WorldScene();
        var heights = Enumerable.Repeat(30f, 16 * 16).ToArray();
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 16, heights) { RegionHandle = 1 });
        scene.AddOrUpdate(new WorldTerrainPatch(1, 0, 16, heights) { RegionHandle = 2 });
        scene.SetTerrainMaterial(new WorldTerrainMaterial([], [], []));
        scene.SetTerrainMaterials(new Dictionary<ulong, WorldTerrainMaterial>
        {
            [2] = new WorldTerrainMaterial([], [5, 10, 15, 20], [6, 6, 6, 6]),
        });

        var snapshot = scene.Capture();
        Assert.Equal(2, snapshot.Terrain.Count);
        Assert.Contains(snapshot.Terrain, patch => patch.RegionHandle == 2);
        Assert.Single(snapshot.TerrainMaterials);
        var mesh = WorldMeshBuilder.Build(snapshot, new Vector3(8, 8, 5), 128);
        var terrainBatches = mesh.Batches.Where(batch => batch.IsTerrain).ToArray();

        // Both patch centres are within 26.7 m of the camera, so the per-patch rule keeps the 1 m
        // grid: patch 0 has an east stitch row (17x16) and patch 1 is isolated (16x16).
        Assert.Equal(528, mesh.Vertices.Length);

        // Same detail textures, so one batch; each region's bands are in its vertices' composition (UV1.x). Region 1
        // has none and takes the TerrainColorStartHeight/HeightRange defaults (20/60 m), so 30 m terrain sits low in
        // the layers, while region 2's 5-10 m starts over 6 m ranges push it to the top layer.
        Assert.Single(terrainBatches);
        var regionOne = mesh.Vertices.Where(vertex => vertex.Position.X < 15.5f).Average(vertex => vertex.TextureCoordinate1.X);
        var regionTwo = mesh.Vertices.Where(vertex => vertex.Position.X > 16.5f).Average(vertex => vertex.TextureCoordinate1.X);
        Assert.InRange(regionOne, 0f, 1.5f);
        Assert.InRange(regionTwo, 2.5f, 3f);
    }

    [Fact]
    public void TerrainBatchAdvertisesLegacyBlendTexturesWithoutPbrMaterials()
    {
        var textureIds = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 16, new float[16 * 16]));
        scene.SetTerrainMaterial(new WorldTerrainMaterial(textureIds, [10, 20, 30, 40], [5, 5, 5, 5])
        {
            PbrAdvertised = true,
            PbrTransformsAdvertised = true,
        });

        var snapshot = scene.Capture();
        var mesh = WorldMeshBuilder.Build(snapshot, new Vector3(8, 8, 5), 63);
        var terrain = Assert.Single(mesh.Batches);

        Assert.True(terrain.IsTerrain);
        Assert.Equal(textureIds, terrain.TerrainTextureIds);
        Assert.Null(terrain.TerrainPbr);
        Assert.Contains(mesh.Vertices, vertex => vertex.TextureCoordinate != new Vector2(-1, -1));
    }

    private static WorldMesh BuildObjectMesh(WorldPrimitiveParameters parameters)
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with { Parameters = parameters });
        return WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);
    }

    private static int MeshSignature(WorldMesh mesh)
    {
        var hash = new HashCode();
        hash.Add(mesh.Vertices.Length);
        hash.Add(mesh.Indices.Length);
        foreach (var vertex in mesh.Vertices)
        {
            hash.Add(MathF.Round(vertex.Position.X, 4));
            hash.Add(MathF.Round(vertex.Position.Y, 4));
            hash.Add(MathF.Round(vertex.Position.Z, 4));
        }

        return hash.ToHashCode();
    }

    private static bool IsFinite(Vector3 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }

    private static float[] MatrixValues(Matrix4x4 matrix)
    {
        return
        [
            matrix.M11, matrix.M12, matrix.M13, matrix.M14,
            matrix.M21, matrix.M22, matrix.M23, matrix.M24,
            matrix.M31, matrix.M32, matrix.M33, matrix.M34,
            matrix.M41, matrix.M42, matrix.M43, matrix.M44,
        ];
    }

    [Fact]
    public void ReleasedTexturePixelsKeepTheCompressedPayload()
    {
        using var compressedUploads = EnableCompressedUploads();
        var scene = new WorldScene();
        var textureId = Guid.NewGuid();
        var rgba = new byte[4 * 4 * 4];
        var mip = new byte[2 * 2 * 4];
        var compressed = new WorldCompressedTexture(
            WorldTextureCompression.Bc1,
            4,
            4,
            new byte[][] { new byte[8], new byte[8] });
        var texture = new WorldTextureAsset(textureId, 4, 4, rgba, HasAlpha: false)
        {
            MipLevels = [mip],
            Compressed = compressed,
        };

        scene.ApplyTexture(texture);
        // Compressed textures release their CPU pixels at apply time; only the BC payload stays.
        Assert.Equal(compressed.ByteCount, scene.TextureBytes);
        Assert.Equal(1, scene.ReleasedTexturePixels);
        Assert.True(scene.TryGetTexture(textureId, out var released));
        Assert.NotNull(released);
        Assert.Empty(released.Rgba);
        Assert.Null(released.MipLevels);
        Assert.Same(compressed, released.Compressed);

        // Releasing again, or releasing an uncompressed texture, is a no-op.
        Assert.False(scene.ReleaseTexturePixels(textureId));
        var plainId = Guid.NewGuid();
        scene.ApplyTexture(new WorldTextureAsset(plainId, 1, 1, new byte[4], HasAlpha: false));
        Assert.False(scene.ReleaseTexturePixels(plainId));
    }

    [Fact]
    public void ReapplyingTheSameTextureCopyDoesNotBumpTextureRevisionOrReleaseAgain()
    {
        using var compressedUploads = EnableCompressedUploads();
        var scene = new WorldScene();
        var textureId = Guid.NewGuid();
        var rgba = new byte[4 * 4 * 4];
        var compressed = new WorldCompressedTexture(
            WorldTextureCompression.Bc1,
            4,
            4,
            new byte[][] { new byte[8], new byte[8] });
        var texture = new WorldTextureAsset(textureId, 4, 4, rgba, HasAlpha: false)
        {
            MipLevels = [new byte[2 * 2 * 4]],
            Compressed = compressed,
        };
        var generation = scene.CaptureVersion().Generation;

        Assert.True(scene.ApplyTexture(generation, texture));
        var revision = scene.CaptureVersion().TextureRevision;
        Assert.Equal(1, scene.ReleasedTexturePixels);

        // Prioritized service requests return a fresh record sharing the decoded arrays.
        Assert.False(scene.ApplyTexture(generation, texture with { Retain = true }));
        Assert.Equal(revision, scene.CaptureVersion().TextureRevision);
        Assert.Equal(1, scene.ReleasedTexturePixels);
        Assert.True(scene.TryGetTexture(textureId, out var resident));
        Assert.NotNull(resident);
        Assert.True(resident.Retain);

        // Loading the original asset again after ApplyTexture stripped its CPU pixels is also a no-op.
        Assert.False(scene.ApplyTexture(generation, texture));
        Assert.Equal(revision, scene.CaptureVersion().TextureRevision);
        Assert.Equal(1, scene.ReleasedTexturePixels);

        // A genuinely different payload (for example a demand upgrade) still replaces the entry.
        var upgraded = texture with
        {
            Compressed = new WorldCompressedTexture(
                WorldTextureCompression.Bc1,
                4,
                4,
                new byte[][] { new byte[8] }),
        };
        Assert.True(scene.ApplyTexture(generation, upgraded));
        Assert.Equal(revision + 1, scene.CaptureVersion().TextureRevision);
    }

    [Fact]
    public void DynamicBuildSnapshotCopiesOnlyWornDynamicAttachmentTransforms()
    {
        var scene = new WorldScene();
        var avatar = CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            LocalId = 10,
            Shape = WorldPrimitiveShape.Avatar,
        };
        var dynamicAttachment = CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            LocalId = 11,
            ParentLocalId = 10,
            AttachmentPoint = 1,
            Parameters = new WorldPrimitiveParameters { PathCurve = 0x80 },
        };
        var rigidAttachment = CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            LocalId = 12,
            ParentLocalId = 10,
            AttachmentPoint = 2,
        };
        var animeshAttachment = CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            LocalId = 13,
            ParentLocalId = 10,
            AttachmentPoint = 3,
        };
        scene.AddOrUpdate(avatar);
        scene.AddOrUpdate(dynamicAttachment);
        scene.AddOrUpdate(rigidAttachment);
        scene.AddOrUpdate(animeshAttachment);
        var transforms = new Dictionary<Guid, Matrix4x4>
        {
            [dynamicAttachment.Id] = Matrix4x4.CreateTranslation(1, 0, 0),
            [rigidAttachment.Id] = Matrix4x4.CreateTranslation(2, 0, 0),
            [animeshAttachment.Id] = Matrix4x4.CreateTranslation(3, 0, 0),
        };
        scene.SetAvatarAttachmentTransforms(transforms, transforms);

        var snapshot = scene.CaptureDynamicBuild();
        Assert.Single(snapshot.AvatarAttachmentLocalTransforms);
        Assert.True(snapshot.AvatarAttachmentLocalTransforms.ContainsKey(dynamicAttachment.Id));
        Assert.Empty(snapshot.AvatarAttachmentTransforms);
        Assert.Empty(snapshot.AvatarAttachmentSkins);

        var withAnimesh = scene.CaptureDynamicBuild(new Dictionary<Guid, Matrix4x4[]>
        {
            [animeshAttachment.Id] = [],
        });
        Assert.Equal(2, withAnimesh.AvatarAttachmentLocalTransforms.Count);
        Assert.True(withAnimesh.AvatarAttachmentLocalTransforms.ContainsKey(dynamicAttachment.Id));
        Assert.True(withAnimesh.AvatarAttachmentLocalTransforms.ContainsKey(animeshAttachment.Id));
        Assert.False(withAnimesh.AvatarAttachmentLocalTransforms.ContainsKey(rigidAttachment.Id));
    }

    [Fact]
    public void AppearanceCloudToggleAdvancesOverlayVersionWithoutInvalidatingTheAvatarFragment()
    {
        var scene = new WorldScene();
        var avatarId = Guid.NewGuid();
        var avatar = CreateObject(avatarId, Vector3.Zero) with
        {
            LocalId = 10,
            Shape = WorldPrimitiveShape.Avatar,
        };
        scene.AddOrUpdate(avatar);
        var revisionsBefore = scene.CaptureAvatarRevisions();
        var geometryVersion = scene.AvatarGeometryVersion;

        scene.AddOrUpdate(avatar with { AppearanceLoaded = false });

        Assert.True(scene.AvatarGeometryVersion > geometryVersion);
        Assert.Equal(
            revisionsBefore.Revisions[avatarId],
            scene.CaptureAvatarRevisions().Revisions[avatarId]);
        Assert.False(scene.Capture().Objects.Single(worldObject => worldObject.Id == avatarId).AppearanceLoaded);

        // Clearing the cloud again keeps the same per-avatar revision so the retained fragment hits.
        scene.AddOrUpdate(avatar);
        Assert.Equal(
            revisionsBefore.Revisions[avatarId],
            scene.CaptureAvatarRevisions().Revisions[avatarId]);
        Assert.True(scene.Capture().Objects.Single(worldObject => worldObject.Id == avatarId).AppearanceLoaded);
    }

    [Fact]
    public void AvatarMetadataUpdateKeepsTheCachedFragmentRevision()
    {
        var scene = new WorldScene();
        var avatarId = Guid.NewGuid();
        var avatar = CreateObject(avatarId, Vector3.Zero) with
        {
            LocalId = 10,
            Shape = WorldPrimitiveShape.Avatar,
        };
        scene.AddOrUpdate(avatar);
        var revisionsBefore = scene.CaptureAvatarRevisions();
        var geometryVersion = scene.AvatarGeometryVersion;
        var revisionBefore = scene.Capture().Revision;

        scene.AddOrUpdate(avatar with { HoverText = "hello" });

        Assert.Equal(
            revisionsBefore.Revisions[avatarId],
            scene.CaptureAvatarRevisions().Revisions[avatarId]);
        Assert.Equal(geometryVersion, scene.AvatarGeometryVersion);
        Assert.True(scene.Capture().Revision > revisionBefore);
        Assert.Equal("hello", scene.Capture().Objects.Single(worldObject => worldObject.Id == avatarId).HoverText);

        scene.AddOrUpdate(avatar with { Scale = new Vector3(2f) });
        Assert.True(scene.CaptureAvatarRevisions().Revisions[avatarId] > revisionsBefore.Revisions[avatarId]);
        Assert.True(scene.AvatarGeometryVersion > geometryVersion);
    }

    [Fact]
    public void AvatarOverlayCaptureSharesTheStaticBaseAndSkipsAttachmentTransformMaps()
    {
        var scene = new WorldScene();
        var avatar = CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            LocalId = 10,
            Shape = WorldPrimitiveShape.Avatar,
        };
        var attachment = CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            LocalId = 11,
            ParentLocalId = 10,
            AttachmentPoint = 1,
        };
        scene.AddOrUpdate(avatar);
        scene.AddOrUpdate(attachment);
        var transforms = new Dictionary<Guid, Matrix4x4>
        {
            [attachment.Id] = Matrix4x4.CreateTranslation(2, 0, 0),
        };
        scene.SetAvatarAttachmentTransforms(transforms, transforms);

        var staticBase = scene.Capture(includeAttachmentState: false);
        var overlay = scene.CaptureAvatarOverlay();

        Assert.Same(staticBase.Objects, overlay.Objects);
        Assert.Same(staticBase.Textures, overlay.Textures);
        Assert.Empty(overlay.AvatarAttachmentTransforms);
        Assert.Empty(overlay.AvatarAttachmentLocalTransforms);
        Assert.Same(scene.AvatarSkinFrameLock, overlay.AvatarPoseLock);
    }

    [Fact]
    public void SnapshotsReuseObjectAndTerrainArraysUntilTheirCollectionsChange()
    {
        var scene = new WorldScene();
        var objectId = Guid.NewGuid();
        var original = CreateObject(objectId, new Vector3(1, 2, 3));
        scene.AddOrUpdate(original);
        var first = scene.Capture(includeAttachmentState: false);

        scene.ApplyTexture(new WorldTextureAsset(Guid.NewGuid(), 1, 1, [10, 20, 30, 255], false));
        var afterTexture = scene.Capture(includeAttachmentState: false);
        Assert.NotSame(first, afterTexture);
        Assert.Same(first.Objects, afterTexture.Objects);
        Assert.Same(first.Terrain, afterTexture.Terrain);
        // Builders on any thread share the read-only lookup tables for one object array.
        var localFirst = WorldSnapshotIndex.ObjectsByLocalId(first);
        Assert.Same(localFirst, WorldSnapshotIndex.ObjectsByLocalId(afterTexture));
        var byIdFirst = WorldSnapshotIndex.ObjectsById(first);
        Assert.Same(byIdFirst, WorldSnapshotIndex.ObjectsById(afterTexture));
        Assert.Same(
            WorldSnapshotIndex.TerrainByCoordinate(first),
            WorldSnapshotIndex.TerrainByCoordinate(afterTexture));

        scene.AddOrUpdate(original with { HoverText = "changed" });
        var afterObject = scene.Capture(includeAttachmentState: false);
        Assert.NotSame(first.Objects, afterObject.Objects);
        Assert.NotSame(localFirst, WorldSnapshotIndex.ObjectsByLocalId(afterObject));
        Assert.NotSame(byIdFirst, WorldSnapshotIndex.ObjectsById(afterObject));
        Assert.Equal("changed", afterObject.Objects.Single(worldObject => worldObject.Id == objectId).HoverText);

        // Terrain changes invalidate only the terrain array.
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 4, new float[16]));
        var afterTerrain = scene.Capture(includeAttachmentState: false);
        Assert.Same(afterObject.Objects, afterTerrain.Objects);
        Assert.NotSame(afterObject.Terrain, afterTerrain.Terrain);
    }

    [Fact]
    public void SnapshotsReuseTheTextureDictionaryUntilTexturesChange()
    {
        var scene = new WorldScene();
        var firstId = Guid.NewGuid();
        scene.ApplyTexture(new WorldTextureAsset(firstId, 1, 1, [10, 20, 30, 255], false));
        var first = scene.Capture(includeAttachmentState: false);
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(1, 2, 3)));
        var second = scene.Capture(includeAttachmentState: false);
        Assert.NotSame(first, second);
        Assert.Same(first.Textures, second.Textures);

        var secondId = Guid.NewGuid();
        scene.ApplyTexture(new WorldTextureAsset(secondId, 1, 1, [40, 50, 60, 255], false));
        var third = scene.Capture(includeAttachmentState: false);
        Assert.NotSame(second.Textures, third.Textures);
        Assert.True(third.Textures.ContainsKey(firstId));
        Assert.True(third.Textures.ContainsKey(secondId));
    }

    [Fact]
    public void TerrainPbrSwatchesKeepTheirPixels()
    {
        var scene = new WorldScene();
        var textureId = Guid.NewGuid();
        scene.SetTerrainMaterial(WorldTerrainMaterial.Default with
        {
            PbrMaterials = new WorldSurfaceMaterial?[] { new WorldSurfaceMaterial { TextureId = textureId } },
        });
        scene.ApplyTexture(new WorldTextureAsset(textureId, 4, 4, new byte[64], HasAlpha: false)
        {
            Compressed = new WorldCompressedTexture(
                WorldTextureCompression.Bc1,
                4,
                4,
                new byte[][] { new byte[8] }),
        });

        Assert.False(scene.ReleaseTexturePixels(textureId));
        Assert.True(scene.TextureBytes >= 64);
    }

    [Fact]
    public void CapturesAreReusedUntilTheSceneChanges()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        scene.AddOrUpdate(CreateObject(id, Vector3.Zero));

        var first = scene.Capture();
        Assert.Same(first, scene.Capture());
        var staticFirst = scene.Capture(includeAttachmentState: false);
        Assert.Same(staticFirst, scene.Capture(includeAttachmentState: false));

        scene.AddOrUpdate(CreateObject(id, new Vector3(1, 0, 0)));

        var updated = scene.Capture();
        Assert.NotSame(first, updated);
        Assert.Equal(new Vector3(1, 0, 0), Assert.Single(updated.Objects).Position);
    }

    [Fact]
    public void AvatarRevisionsTrackAttachmentOwnersAndClearWithTheEpoch()
    {
        var scene = new WorldScene();
        var firstAvatarId = Guid.NewGuid();
        var secondAvatarId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        scene.AddOrUpdate(CreateObject(firstAvatarId, Vector3.Zero) with
        {
            Shape = WorldPrimitiveShape.Avatar,
            LocalId = 10,
        });
        scene.AddOrUpdate(CreateObject(secondAvatarId, Vector3.Zero) with
        {
            Shape = WorldPrimitiveShape.Avatar,
            LocalId = 11,
        });
        scene.AddOrUpdate(CreateObject(attachmentId, new Vector3(0, 0, 1)) with
        {
            LocalId = 12,
            ParentLocalId = 10,
            AttachmentPoint = 1,
        });

        var before = scene.CaptureAvatarRevisions();
        Assert.Equal(2, before.Revisions.Count);
        var firstRevision = before.Revisions[firstAvatarId];
        var secondRevision = before.Revisions[secondAvatarId];

        // An attachment material change belongs to its linkset owner and leaves the other avatar alone.
        scene.ApplyFaceMaterialOverrides(attachmentId, new Dictionary<int, WorldSurfaceMaterial>
        {
            [0] = new() { TextureId = Guid.NewGuid() },
        });
        var after = scene.CaptureAvatarRevisions();
        Assert.NotEqual(firstRevision, after.Revisions[firstAvatarId]);
        Assert.Equal(secondRevision, after.Revisions[secondAvatarId]);
        Assert.Equal(before.Epoch, after.Epoch);

        // Clearing the scene invalidates every cached fragment through the epoch.
        scene.Clear();
        var cleared = scene.CaptureAvatarRevisions();
        Assert.NotEqual(after.Epoch, cleared.Epoch);
        Assert.Empty(cleared.Revisions);
    }

    [Fact]
    public void RemovingWorldPrimsOrOrphanedAttachmentsKeepsEveryAvatarsCachedRevision()
    {
        // AR9: a prim kill used to bump an owner-less avatar revision, advancing the epoch and so clearing every
        // cached avatar fragment; only the owning avatar's revision may move.
        var scene = new WorldScene();
        var avatarId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        var primId = Guid.NewGuid();
        var orphanId = Guid.NewGuid();
        scene.AddOrUpdate(CreateObject(avatarId, Vector3.Zero) with { Shape = WorldPrimitiveShape.Avatar, LocalId = 10 });
        scene.AddOrUpdate(CreateObject(attachmentId, new Vector3(0, 0, 1)) with { LocalId = 12, ParentLocalId = 10, AttachmentPoint = 1 });
        scene.AddOrUpdate(CreateObject(primId, new Vector3(5, 5, 20)) with { LocalId = 20 });
        scene.AddOrUpdate(CreateObject(orphanId, new Vector3(0, 0, 1)) with { LocalId = 30, ParentLocalId = 99, AttachmentPoint = 2 });
        var before = scene.CaptureAvatarRevisions();

        Assert.True(scene.Remove(primId));
        Assert.True(scene.Remove(orphanId));
        var after = scene.CaptureAvatarRevisions();
        Assert.Equal(before.Epoch, after.Epoch);
        Assert.Equal(before.Revisions[avatarId], after.Revisions[avatarId]);

        // Removing the avatar's own attachment still moves its revision.
        Assert.True(scene.Remove(attachmentId));
        Assert.NotEqual(before.Revisions[avatarId], scene.CaptureAvatarRevisions().Revisions[avatarId]);
    }

    [Fact]
    public void ApplyingEqualFaceMaterialsIsANoOp()
    {
        var scene = new WorldScene();
        var staticId = Guid.NewGuid();
        var avatarId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        scene.AddOrUpdate(CreateObject(staticId, Vector3.Zero));
        scene.AddOrUpdate(CreateObject(avatarId, Vector3.Zero) with
        {
            Shape = WorldPrimitiveShape.Avatar,
            LocalId = 10,
        });
        scene.AddOrUpdate(CreateObject(attachmentId, new Vector3(0, 0, 1)) with
        {
            LocalId = 12,
            ParentLocalId = 10,
            AttachmentPoint = 1,
        });

        Assert.True(scene.TryGetObject(staticId, out var staticObject));
        var staticRevision = scene.CaptureVersion().Revision;
        Assert.False(scene.ApplyFaceMaterials(
            staticId,
            staticObject!.FaceMaterials,
            staticObject.FaceMaterials.ToArray()));
        Assert.Equal(staticRevision, scene.CaptureVersion().Revision);

        var avatarVersion = scene.AvatarGeometryVersion;
        Assert.True(scene.TryGetObject(attachmentId, out var attachment));
        Assert.False(scene.ApplyFaceMaterials(
            attachmentId,
            attachment!.FaceMaterials,
            attachment.FaceMaterials.Select(material => material with { }).ToArray()));
        Assert.Equal(avatarVersion, scene.AvatarGeometryVersion);
    }

    [Fact]
    public void AttachmentChangesShareTheBaseSnapshotAndRefreshOnlyState()
    {
        var scene = new WorldScene();
        var avatarId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        scene.AddOrUpdate(CreateObject(avatarId, Vector3.Zero) with
        {
            Shape = WorldPrimitiveShape.Avatar,
            LocalId = 42,
        });
        scene.SetAvatarAttachmentTransforms(new Dictionary<Guid, Matrix4x4>
        {
            [attachmentId] = Matrix4x4.CreateTranslation(1, 0, 0),
        });
        var first = scene.Capture();

        scene.SetAvatarAttachmentTransforms(new Dictionary<Guid, Matrix4x4>
        {
            [attachmentId] = Matrix4x4.CreateTranslation(2, 0, 0),
        });
        var second = scene.Capture();

        Assert.NotSame(first, second);
        Assert.Same(first.Objects, second.Objects);
        Assert.Same(first.Textures, second.Textures);
        Assert.Equal(2f, second.AvatarAttachmentTransforms[attachmentId].Translation.X, 3);
        Assert.Empty(scene.Capture(includeAttachmentState: false).AvatarAttachmentTransforms);
    }

    [Fact]
    public void SelfAvatarTransformAndTextureApplyInvalidateCaches()
    {
        using var compressedUploads = EnableCompressedUploads();
        var scene = new WorldScene();
        var avatarId = Guid.NewGuid();
        scene.AddOrUpdate(CreateObject(avatarId, Vector3.Zero) with
        {
            Shape = WorldPrimitiveShape.Avatar,
            LocalId = 42,
        });
        var beforeTransform = scene.Capture();
        scene.SetAvatarTransform(avatarId, new Vector3(5, 6, 7), Quaternion.Identity);
        var afterTransform = scene.Capture();
        Assert.NotSame(beforeTransform, afterTransform);
        Assert.Equal(new Vector3(5, 6, 7), Assert.Single(afterTransform.Objects).Position);

        var textureId = Guid.NewGuid();
        var beforeTexture = scene.Capture();
        scene.ApplyTexture(new WorldTextureAsset(textureId, 4, 4, new byte[64], HasAlpha: false)
        {
            Compressed = new WorldCompressedTexture(
                WorldTextureCompression.Bc1,
                4,
                4,
                new byte[][] { new byte[8] }),
        });
        var afterTexture = scene.Capture();
        Assert.NotSame(beforeTexture, afterTexture);
        Assert.Empty(afterTexture.Textures[textureId].Rgba);
        Assert.NotNull(afterTexture.Textures[textureId].Compressed);
    }

    [Fact]
    public void MarkingProbesStaleBumpsTheCaptureRevision()
    {
        // The viewport includes this revision in its probe-capture key, so a settled environment
        // change recaptures static probe cubemaps (the viewer resets reflection maps on sky changes).
        var scene = new WorldScene();
        var before = scene.GetProbeRevision();
        scene.MarkProbesStale();
        Assert.Equal(before + 1, scene.GetProbeRevision());
        var cleared = new WorldScene();
        var clearedBefore = cleared.GetProbeRevision();
        cleared.Clear();
        Assert.True(cleared.GetProbeRevision() > clearedBefore);
    }

    private static WorldSceneObject CreateObject(Guid id, Vector3 position)
    {
        return new WorldSceneObject(
            id,
            1,
            0,
            position,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One);
    }

    private static void AssertVector(Vector3 expected, Vector3 actual)
    {
        Assert.InRange(actual.X, expected.X - 0.0001f, expected.X + 0.0001f);
        Assert.InRange(actual.Y, expected.Y - 0.0001f, expected.Y + 0.0001f);
        Assert.InRange(actual.Z, expected.Z - 0.0001f, expected.Z + 0.0001f);
    }
}
