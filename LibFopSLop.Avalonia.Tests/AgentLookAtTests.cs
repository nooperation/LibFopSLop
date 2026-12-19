using System;
using System.Numerics;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class AgentLookAtTests
    {
        // Camera 5 m behind the origin looking along +X (region axes: +Y is left, +Z up).
        private static readonly WorldCameraPose Pose = new(new Vector3(-5f, 0f, 0f), Vector3.Zero);

        [Fact]
        public void CenteredCursorLooksAlongTheCamera()
        {
            var axis = MainViewModel.FreeLookAxis(Pose, 0.5f, 0.5f);
            Assert.NotNull(axis);
            AssertNear(Vector3.UnitX, axis!.Value);
        }

        [Fact]
        public void CursorAtTheRightEdgeTurnsFortyFiveDegreesRight()
        {
            var axis = MainViewModel.FreeLookAxis(Pose, 1f, 0.5f)!.Value;
            var expected = Vector3.Normalize(new Vector3(1f, -1f, 0f));
            AssertNear(expected, axis);
        }

        [Fact]
        public void CursorAtTheTopLooksFortyFiveDegreesUp()
        {
            var axis = MainViewModel.FreeLookAxis(Pose, 0.5f, 0f)!.Value;
            AssertNear(Vector3.Normalize(new Vector3(1f, 0f, 1f)), axis);
        }

        [Fact]
        public void DegenerateCameraGivesNoAxis()
        {
            Assert.Null(MainViewModel.FreeLookAxis(new WorldCameraPose(Vector3.One, Vector3.One), 0.5f, 0.5f));
            Assert.Null(MainViewModel.FreeLookAxis(new WorldCameraPose(Vector3.Zero, new Vector3(0f, 0f, 3f)), 0.5f, 0.5f));
        }

        [Fact]
        public void LimitPullsFarTargetsToTwoMetresAlongTheSameDirection()
        {
            var head = new Vector3(10f, 10f, 21.6f);
            var far = MainViewModel.LimitLookAtPoint(head, head + new Vector3(30f, 40f, 0f));
            AssertNear(head + new Vector3(1.2f, 1.6f, 0f), far);
            var near = head + new Vector3(0.5f, 0f, 0.5f);
            Assert.Equal(near, MainViewModel.LimitLookAtPoint(head, near));
        }

        private static void AssertNear(Vector3 expected, Vector3 actual)
        {
            Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"expected {expected}, got {actual}");
        }
    }
}
