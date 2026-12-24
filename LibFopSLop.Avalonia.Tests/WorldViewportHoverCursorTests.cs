using Avalonia.Input;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldViewportHoverCursorTests
    {
        [Theory]
        [InlineData(ObjectClickAction.Buy, false, ObjectClickAction.Buy)]
        [InlineData(ObjectClickAction.Buy, true, ObjectClickAction.Touch)]
        [InlineData(ObjectClickAction.Pay, true, ObjectClickAction.Touch)]
        [InlineData(ObjectClickAction.Sit, true, ObjectClickAction.Sit)]
        public void RlvBuyDropsBuyAndPayClickActions(ObjectClickAction action, bool blocked, ObjectClickAction expected)
        {
            Assert.Equal(expected, WorldViewport.ApplyBuyBlock(action, blocked));
        }

        [Fact]
        public void BlockedBuyActionShowsTheArrowWithoutTouch()
        {
            var action = WorldViewport.ApplyBuyBlock(ObjectClickAction.Buy, true);

            Assert.Equal(StandardCursorType.Arrow, WorldViewport.ResolveHoverCursor(action, ObjectFlags.None, ObjectFlags.None, false));
            Assert.Equal(StandardCursorType.Hand, WorldViewport.ResolveHoverCursor(action, ObjectFlags.HandlesTouch, ObjectFlags.None, false));
        }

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
