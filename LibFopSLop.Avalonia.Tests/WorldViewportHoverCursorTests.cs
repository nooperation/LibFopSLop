using Avalonia.Input;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldViewportHoverCursorTests
    {
        [Fact]
        public void PhysicsShowsTheGrabCursorWithoutMoveRights()
        {
            // LLToolPie::handleHover checks flagUsePhysics only; CanMove is not part of the cursor gate.
            Assert.Equal(
                StandardCursorType.SizeAll,
                WorldViewport.ResolveHoverCursor(
                    ObjectClickAction.Touch,
                    ObjectFlags.Physics,
                    ObjectFlags.Physics,
                    isHud: false));
        }

        [Fact]
        public void RootPhysicsAndTouchApplyToUntouchedChildren()
        {
            Assert.Equal(
                StandardCursorType.SizeAll,
                WorldViewport.ResolveHoverCursor(
                    ObjectClickAction.Touch,
                    ObjectFlags.None,
                    ObjectFlags.Physics,
                    isHud: false));
            Assert.Equal(
                StandardCursorType.Hand,
                WorldViewport.ResolveHoverCursor(
                    ObjectClickAction.Touch,
                    ObjectFlags.None,
                    ObjectFlags.HandlesTouch,
                    isHud: false));
        }

        [Fact]
        public void PayRequiresTheTakesMoneyFlag()
        {
            Assert.Equal(
                StandardCursorType.Arrow,
                WorldViewport.ResolveHoverCursor(
                    ObjectClickAction.Pay,
                    ObjectFlags.None,
                    ObjectFlags.None,
                    isHud: false));
            Assert.Equal(
                StandardCursorType.Hand,
                WorldViewport.ResolveHoverCursor(
                    ObjectClickAction.Pay,
                    ObjectFlags.None,
                    ObjectFlags.TakesMoney,
                    isHud: false));
        }

        [Fact]
        public void DisabledSuppressesTouchAndHudCursors()
        {
            Assert.Equal(
                StandardCursorType.Arrow,
                WorldViewport.ResolveHoverCursor(
                    ObjectClickAction.Disabled,
                    ObjectFlags.HandlesTouch,
                    ObjectFlags.None,
                    isHud: false));
            Assert.Equal(
                StandardCursorType.Arrow,
                WorldViewport.ResolveHoverCursor(
                    ObjectClickAction.Disabled,
                    ObjectFlags.HandlesTouch | ObjectFlags.Physics,
                    ObjectFlags.None,
                    isHud: true));
        }

        [Fact]
        public void TypedActionsAndHudsUseTheHand()
        {
            Assert.Equal(
                StandardCursorType.Hand,
                WorldViewport.ResolveHoverCursor(
                    ObjectClickAction.Sit,
                    ObjectFlags.None,
                    ObjectFlags.None,
                    isHud: false));
            Assert.Equal(
                StandardCursorType.Hand,
                WorldViewport.ResolveHoverCursor(
                    ObjectClickAction.Touch,
                    ObjectFlags.None,
                    ObjectFlags.None,
                    isHud: true));
        }
    }
}
