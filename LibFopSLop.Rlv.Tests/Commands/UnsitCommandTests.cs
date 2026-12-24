using LibFopSLop.Rlv.Tests.Mocking;

namespace LibFopSLop.Rlv.Tests.Commands
{
    public class UnsitCommandTests : RestrictionsBase
    {
        #region @unsit=force

        [Fact]
        public async Task ForceUnSit()
        {
            Assert.True(await _rlv.ProcessMessage("@unsit=force", _sender.Id, _sender.Name));
        }

        private static readonly Guid OtherObject = new("22222222-2222-4222-8222-222222222222");

        [Fact]
        public async Task ForceUnSit_NotSeated_DoesNothing()
        {
            Assert.True(await _rlv.ProcessMessage("@unsit=force", _sender.Id, _sender.Name));
            _actionCallbacks.Verify(e => e.UnsitAsync(It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task ForceUnSit_Seated_CallsTheAction()
        {
            _queryCallbacks.Setup(e => e.IsSittingAsync(default)).ReturnsAsync(true);

            Assert.True(await _rlv.ProcessMessage("@unsit=force", _sender.Id, _sender.Name));
            _actionCallbacks.Verify(e => e.UnsitAsync(It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task ForceUnSit_UnsitFromAnotherObject_IsRefused()
        {
            await _rlv.ProcessMessage("@unsit=n", OtherObject, "Other");
            _queryCallbacks.Setup(e => e.IsSittingAsync(default)).ReturnsAsync(true);

            Assert.False(await _rlv.ProcessMessage("@unsit=force", _sender.Id, _sender.Name));
            _actionCallbacks.Verify(e => e.UnsitAsync(It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task ForceUnSit_OwnUnsit_IsAllowed()
        {
            // The seat that holds @unsit=n can still stand the avatar up
            await _rlv.ProcessMessage("@unsit=n", _sender.Id, _sender.Name);
            _queryCallbacks.Setup(e => e.IsSittingAsync(default)).ReturnsAsync(true);

            Assert.True(await _rlv.ProcessMessage("@unsit=force", _sender.Id, _sender.Name));
            _actionCallbacks.Verify(e => e.UnsitAsync(It.IsAny<CancellationToken>()), Times.Once);
        }

        #endregion
    }
}
