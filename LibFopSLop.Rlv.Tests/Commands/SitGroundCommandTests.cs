using LibFopSLop.Rlv.Tests.Mocking;

namespace LibFopSLop.Rlv.Tests.Commands
{
    public class SitGroundCommandTests : RestrictionsBase
    {

        #region @sitground=force

        [Fact]
        public async Task ForceSitGround()
        {
            Assert.True(await _rlv.ProcessMessage("@sitground=force", _sender.Id, _sender.Name));
        }

        private static readonly Guid OtherObject = new("22222222-2222-4222-8222-222222222222");

        [Fact]
        public async Task ForceSitGround_CallsTheAction()
        {
            Assert.True(await _rlv.ProcessMessage("@sitground=force", _sender.Id, _sender.Name));
            _actionCallbacks.Verify(e => e.SitGroundAsync(It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task ForceSitGround_SitFromAnotherObject_IsRefused()
        {
            await _rlv.ProcessMessage("@sit=n", OtherObject, "Other");

            Assert.False(await _rlv.ProcessMessage("@sitground=force", _sender.Id, _sender.Name));
            _actionCallbacks.Verify(e => e.SitGroundAsync(It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task ForceSitGround_OwnSit_IsAllowed()
        {
            await _rlv.ProcessMessage("@sit=n", _sender.Id, _sender.Name);

            Assert.True(await _rlv.ProcessMessage("@sitground=force", _sender.Id, _sender.Name));
        }

        [Fact]
        public async Task ForceSitGround_SeatedUnderAnotherObjectsUnsit_IsRefused()
        {
            await _rlv.ProcessMessage("@unsit=n", OtherObject, "Other");
            _queryCallbacks.Setup(e => e.IsSittingAsync(default)).ReturnsAsync(true);

            Assert.False(await _rlv.ProcessMessage("@sitground=force", _sender.Id, _sender.Name));
        }

        #endregion
    }
}
