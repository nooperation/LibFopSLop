using System.Numerics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class FollowCameraTests
    {
        private const float Frame = 1f / 60f;

        [Fact]
        public void PropertiesClampLikeTheOfficialSetters()
        {
            var parameters = WorldFollowCamParams.FromProperties(
            [
                new CameraProperty(CameraPropertyType.Distance, 0.1f),
                new CameraProperty(CameraPropertyType.Pitch, 120f),
                new CameraProperty(CameraPropertyType.FocusOffsetZ, 40f),
                new CameraProperty(CameraPropertyType.PositionLag, 9f),
                new CameraProperty(CameraPropertyType.BehindnessAngle, -5f),
                new CameraProperty(CameraPropertyType.PositionX, 12f),
                new CameraProperty(CameraPropertyType.PositionLocked, 1f),
            ]);

            Assert.Equal(0.5f, parameters.Distance);
            Assert.Equal(80f, parameters.Pitch);
            // Setting any focus-offset component replaces the whole vector; missing components are zero.
            Assert.Equal(new Vector3(0f, 0f, 10f), parameters.FocusOffset);
            Assert.Equal(3f, parameters.PositionLag);
            Assert.Equal(0f, parameters.BehindnessAngle);
            Assert.Equal(new Vector3(12f, 0f, 0f), parameters.Position);
            Assert.True(parameters.PositionLocked);
            Assert.Null(parameters.Focus);
            Assert.Equal(new Vector3(1f, 0f, 0f), WorldFollowCamParams.FromProperties([]).FocusOffset);
        }

        [Fact]
        public void TheCameraSettlesBehindTheSubjectOneThresholdShortOfIdeal()
        {
            var camera = new WorldFollowCam();
            camera.Reset(new Vector3(-5f, 0f, 0f), new Vector3(1f, 0f, 0f), Vector3.Zero, Quaternion.Identity);
            var parameters = new WorldFollowCamParams();
            for (var step = 0; step < 600; step++)
            {
                camera.CopyParams(parameters, Vector3.Zero);
                camera.SetSubject(Vector3.Zero, Quaternion.Identity);
                camera.Update(Frame);
            }

            // Ideal eye: focus-offset subject (1,0,0) minus 3 m toward the camera = (-2,0,0); the 1 m position
            // threshold stops the pull 1 m short.
            var pose = camera.Pose(Vector3.Zero, Quaternion.Identity);
            Assert.Equal(-3f, pose.Eye.X, 2);
            Assert.Equal(0f, pose.Eye.Y, 2);
            Assert.Equal(0f, pose.Eye.Z, 2);
        }

        [Fact]
        public void BehindnessTurnsASideCameraBackInsideTheAllowedSlice()
        {
            var camera = new WorldFollowCam();
            // Subject faces +X; the camera starts 4 m to its left, 90 degrees off the back direction.
            camera.Reset(new Vector3(1f, 4f, 0f), new Vector3(1f, 0f, 0f), Vector3.Zero, Quaternion.Identity);
            var parameters = new WorldFollowCamParams { BehindnessAngle = 10f, BehindnessLag = 0f, PositionThreshold = 4f };
            camera.CopyParams(parameters, Vector3.Zero);
            camera.SetSubject(Vector3.Zero, Quaternion.Identity);
            camera.Update(Frame);
            var eye = camera.Pose(Vector3.Zero, Quaternion.Identity).Eye;
            // Not settled yet (the relative pose lags 0.05 s), but well inside the turn toward the back.
            for (var step = 0; step < 120; step++)
            {
                camera.CopyParams(parameters, Vector3.Zero);
                camera.SetSubject(Vector3.Zero, Quaternion.Identity);
                camera.Update(Frame);
            }

            eye = camera.Pose(Vector3.Zero, Quaternion.Identity).Eye;
            var fromFocus = eye - new Vector3(1f, 0f, 0f);
            var angle = MathF.Abs(MathF.Atan2(fromFocus.Y, -fromFocus.X)) * 180f / MathF.PI;
            Assert.True(angle <= 10.5f, $"camera stayed {angle} degrees off the back");
        }

        [Fact]
        public void ALockedScriptPositionStaysFixedInTheWorld()
        {
            var camera = new WorldFollowCam();
            camera.Reset(new Vector3(-3f, 0f, 1f), Vector3.Zero, Vector3.Zero, Quaternion.Identity);
            var parameters = new WorldFollowCamParams { Position = new Vector3(10f, 20f, 5f), PositionLocked = true };
            var frameOffset = new Vector3(256f, 0f, 0f);
            for (var step = 0; step < 30; step++)
            {
                var subject = new Vector3(256f + step * 0.1f, 0f, 0f);
                camera.CopyParams(parameters, frameOffset);
                camera.SetSubject(subject, Quaternion.Identity);
                camera.Update(Frame);
                Assert.Equal(new Vector3(266f, 20f, 5f), camera.Pose(subject, Quaternion.Identity).Eye);
            }

            // A locked position ignores the wheel.
            Assert.True(camera.PositionLocked);
        }

        [Fact]
        public void ZoomingInPastTheMinimumReportsIt()
        {
            var camera = new WorldFollowCam();
            camera.CopyParams(new WorldFollowCamParams { Distance = 1f }, Vector3.Zero);
            camera.Zoom(-3f);
            Assert.False(camera.ZoomedToMinimumDistance);
            camera.Zoom(-20f);
            Assert.True(camera.ZoomedToMinimumDistance);
            Assert.Equal(WorldFollowCamParams.MinimumDistance, camera.SimulatedDistance);
            // Each click adds a tenth of the current distance: 200 clicks from 0.5 m add 10 m, the next 200 hit the cap.
            camera.Zoom(200f);
            Assert.Equal(10.5f, camera.SimulatedDistance, 3);
            camera.Zoom(200f);
            Assert.Equal(WorldFollowCam.MaximumDistanceFromSubject, camera.SimulatedDistance);
            // A new scripted distance replaces the user zoom.
            camera.CopyParams(new WorldFollowCamParams { Distance = 4f }, Vector3.Zero);
            Assert.Equal(4f, camera.SimulatedDistance);
        }

        [Fact]
        public void ASitCameraReplacesTheThirdPersonViewAndFocusOverridesIt()
        {
            var camera = new WorldCamera();
            var sit = new WorldCameraPose(new Vector3(120f, 128f, 30f), new Vector3(128f, 128f, 26f));
            for (var step = 0; step < 240; step++)
            {
                camera.Update(new Vector3(128f, 128f, 26f), Vector3.UnitX, Quaternion.Identity, Vector3.Zero, sit);
                camera.Advance(Frame);
            }

            var pose = camera.CapturePose();
            Assert.Equal(sit.Eye.X, pose.Eye.X, 2);
            Assert.Equal(sit.Eye.Z, pose.Eye.Z, 2);
            Assert.Equal(sit.Focus.X, pose.Focus.X, 2);
            Assert.True(camera.CaptureFollowState().SitCamera);

            // A scripted follow camera wins over the sit camera (llagentcamera.cpp:1705 before :1752).
            camera.ScriptedFollow = new WorldFollowCamParams();
            camera.Advance(Frame);
            Assert.True(camera.CaptureFollowState().Following);
            Assert.False(camera.CaptureFollowState().SitCamera);
        }

        [Fact]
        public void TheWorldCameraEntersAndLeavesFollowModeFromThirdPerson()
        {
            var camera = new WorldCamera();
            camera.Update(new Vector3(128f, 128f, 25f), Vector3.UnitX);
            camera.Advance(Frame);
            Assert.False(camera.CaptureFollowState().Following);

            camera.ScriptedFollow = new WorldFollowCamParams { Distance = 6f, PositionLag = 0f, PositionThreshold = 0f, FocusLag = 0f, FocusThreshold = 0f };
            for (var step = 0; step < 120; step++)
            {
                camera.Update(new Vector3(128f, 128f, 25f), Vector3.UnitX);
                camera.Advance(Frame);
            }

            Assert.True(camera.CaptureFollowState().Following);
            var pose = camera.CapturePose();
            // With no lag or threshold the eye sits 6 m behind the focus-offset point (129,128,25).
            Assert.Equal(6f, Vector3.Distance(pose.Eye, new Vector3(129f, 128f, 25f)), 1);
            Assert.True(pose.Eye.X < 128f);

            camera.Mouselook = true;
            camera.Advance(Frame);
            Assert.False(camera.CaptureFollowState().Following);
            camera.Mouselook = false;
            camera.Advance(Frame);
            Assert.True(camera.CaptureFollowState().Following);

            camera.ScriptedFollow = null;
            Assert.False(camera.CaptureFollowState().Following);
        }
    }
}
