using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldCameraSteeringTests
    {
        [Fact]
        public void ClockwiseFlipsWhenThePickCrossesTheAvatar()
        {
            var eye = new Vector3(0f, -4f, 21.5f);
            var origin = new Vector3(0f, 0f, 20f);
            Assert.False(WorldCameraSteering.IsClockwise(eye, origin, new Vector3(0f, 10f, 19f)));
            Assert.True(WorldCameraSteering.IsClockwise(eye, origin, new Vector3(0f, -10f, 19f)));
        }

        [Fact]
        public void IdenticalRaysProduceNoTurn()
        {
            var eye = new Vector3(0f, -4f, 21.5f);
            var origin = new Vector3(0f, 0f, 20f);
            var heading = new Vector3(0f, 1f, 0f);
            var pick = new Vector3(0f, 10f, 19f);
            Assert.True(WorldCameraSteering.TryComputeYawDelta(
                eye, origin, heading, pick,
                new Vector3(0.6f, 0.8f, 0f), new Vector3(0.6f, 0.8f, 0f), clockwise: false, out var delta));
            Assert.Equal(0f, delta, 6);
        }

        [Fact]
        public void SphereIntersectionConvertsTheRayAngleIntoABodyYawDelta()
        {
            var eye = new Vector3(0f, -4f, 21.5f);
            var origin = new Vector3(0f, 0f, 20f);
            var heading = new Vector3(0f, 1f, 0f);
            var pick = new Vector3(0f, 10f, 19f);

            // Rotation centre (0,0,19), radius 10, adjusted camera (0,-4,19). The old ray is straight
            // ahead; the new 3-4-5 ray meets the sphere at (7.7446, 6.3262).
            Assert.True(WorldCameraSteering.TryComputeYawDelta(
                eye, origin, heading, pick,
                new Vector3(0.6f, 0.8f, 0f), new Vector3(0f, 1f, 0f), clockwise: false, out var delta));

            // yaw_angle = atan2(offset · left, offset · at); not clockwise negates the delta.
            var expected = -MathF.Atan2(-7.7446f, 6.3262f);
            Assert.Equal(expected, delta, 3);
            Assert.True(delta > 0f);
        }

        [Fact]
        public void SteeringNegatesTheDeltaWithTheClockwiseFlag()
        {
            var eye = new Vector3(0f, -4f, 21.5f);
            var origin = new Vector3(0f, 0f, 20f);
            var heading = new Vector3(0f, 1f, 0f);
            // The pick is south of the avatar, on the camera's side, so mClockwise is true.
            var pick = new Vector3(0f, -10f, 19f);
            Assert.True(WorldCameraSteering.IsClockwise(eye, origin, pick));
            Assert.True(WorldCameraSteering.TryComputeYawDelta(
                eye, origin, heading, pick,
                new Vector3(0.6f, 0.8f, 0f), new Vector3(0f, 1f, 0f), clockwise: true, out var clockwiseDelta));
            Assert.True(WorldCameraSteering.TryComputeYawDelta(
                eye, origin, heading, pick,
                new Vector3(0.6f, 0.8f, 0f), new Vector3(0f, 1f, 0f), clockwise: false, out var counterClockwiseDelta));
            Assert.Equal(clockwiseDelta, -counterClockwiseDelta, 5);
            Assert.NotEqual(0f, clockwiseDelta);
        }

        [Fact]
        public void AFarOutsideSphereUsesTheOfficialTangentFallback()
        {
            // The camera is 20 m from the avatar's axis while the pick is only 5 m out, so both rays miss
            // the sphere. The current ray points +X (fallback sign negative); the old ray points -X (its
            // own sign would be positive). The official old-angle fallback reads mouse_ray (the current
            // ray) instead of old_mouse_ray (lltoolpie.cpp:2138-2146), so both angles are equal and
            // nothing turns.
            var eye = new Vector3(0f, -20f, 21.5f);
            var origin = new Vector3(0f, 0f, 20f);
            var heading = new Vector3(0f, 1f, 0f);
            var pick = new Vector3(0f, 5f, 19f);
            Assert.True(WorldCameraSteering.TryComputeYawDelta(
                eye, origin, heading, pick,
                new Vector3(0.6f, 0.8f, 0f), new Vector3(-0.8f, 0.6f, 0f), clockwise: false, out var delta));
            Assert.Equal(0f, delta, 6);
        }

        [Fact]
        public void VerticalMouseRaysAreRejected()
        {
            var eye = new Vector3(0f, -4f, 21.5f);
            var origin = new Vector3(0f, 0f, 20f);
            var heading = new Vector3(0f, 1f, 0f);
            var pick = new Vector3(0f, 10f, 19f);
            Assert.False(WorldCameraSteering.TryComputeYawDelta(
                eye, origin, heading, pick,
                new Vector3(0f, 0f, 1f), new Vector3(0f, 1f, 0f), clockwise: false, out _));
            Assert.False(WorldCameraSteering.TryComputeYawDelta(
                eye, origin, heading, pick,
                new Vector3(0f, 1f, 0f), new Vector3(0f, 0f, 1f), clockwise: false, out _));
        }
    }
}
