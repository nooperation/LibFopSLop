using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldViewportGrabCursorTests
    {
        [Fact]
        public void PhysicalMovableObjectsEnterTheCenteredGrab()
        {
            Assert.Equal(
                WorldViewport.GrabCursorKind.ActiveCenter,
                WorldViewport.ResolveGrabCursorKind(
                    ObjectFlags.Physics | ObjectFlags.CanMove,
                    mouselook: false));
        }

        [Fact]
        public void PhysicalObjectsWithoutMoveRightsAreLockedEvenWhenTouchable()
        {
            Assert.Equal(
                WorldViewport.GrabCursorKind.Locked,
                WorldViewport.ResolveGrabCursorKind(ObjectFlags.Physics, mouselook: false));
            Assert.Equal(
                WorldViewport.GrabCursorKind.Locked,
                WorldViewport.ResolveGrabCursorKind(
                    ObjectFlags.Physics | ObjectFlags.HandlesTouch,
                    mouselook: false));
        }

        [Fact]
        public void CharactersAreLockedEvenWithMoveRights()
        {
            Assert.Equal(
                WorldViewport.GrabCursorKind.Locked,
                WorldViewport.ResolveGrabCursorKind(
                    ObjectFlags.Physics | ObjectFlags.CanMove | ObjectFlags.Character,
                    mouselook: false));
        }

        [Fact]
        public void NonPhysicalTouchablesUseTheNonPhysicalGrab()
        {
            Assert.Equal(
                WorldViewport.GrabCursorKind.NonPhysical,
                WorldViewport.ResolveGrabCursorKind(ObjectFlags.HandlesTouch, mouselook: false));
            Assert.Equal(
                WorldViewport.GrabCursorKind.NonPhysical,
                WorldViewport.ResolveGrabCursorKind(
                    ObjectFlags.HandlesTouch | ObjectFlags.CanMove,
                    mouselook: false));
        }

        [Fact]
        public void CtrlGrabOfANonPhysicalMovableIsCenteredInThirdPersonOnly()
        {
            Assert.Equal(
                WorldViewport.GrabCursorKind.ActiveCenter,
                WorldViewport.ResolveGrabCursorKind(ObjectFlags.CanMove, mouselook: false));
            // In mouselook the official grab tool locks non-physical non-touchable objects.
            Assert.Equal(
                WorldViewport.GrabCursorKind.Locked,
                WorldViewport.ResolveGrabCursorKind(ObjectFlags.CanMove, mouselook: true));
        }
    }
}
