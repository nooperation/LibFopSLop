using LibFopSLop.Rlv.Tests.Mocking;

namespace LibFopSLop.Rlv.Tests.Commands
{
    public class FlyCommandTests : RestrictionsBase
    {
        private static readonly Guid OtherObject = new("22222222-2222-4222-8222-222222222222");

        [Theory]
        [InlineData("@fly=force", true)]
        [InlineData("@fly:true=force", true)]
        [InlineData("@fly:1=force", true)]
        [InlineData("@fly:false=force", false)]
        [InlineData("@fly:0=force", false)]
        public async Task ForceFly(string command, bool expected)
        {
            Assert.True(await _rlv.ProcessMessage(command, _sender.Id, _sender.Name));
            _actionCallbacks.Verify(e => e.SetFlyingAsync(expected, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task ForceFly_BadOption_Fails()
        {
            Assert.False(await _rlv.ProcessMessage("@fly:maybe=force", _sender.Id, _sender.Name));
            _actionCallbacks.Verify(e => e.SetFlyingAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task ForceFly_FlyHeldByAnotherObject_StartIsRefusedStopIsNot()
        {
            await _rlv.ProcessMessage("@fly=n", OtherObject, "Other");

            Assert.False(await _rlv.ProcessMessage("@fly=force", _sender.Id, _sender.Name));
            Assert.True(await _rlv.ProcessMessage("@fly:false=force", _sender.Id, _sender.Name));
            _actionCallbacks.Verify(e => e.SetFlyingAsync(true, It.IsAny<CancellationToken>()), Times.Never);
            _actionCallbacks.Verify(e => e.SetFlyingAsync(false, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task ForceFly_OwnFlyRestriction_IsIgnored()
        {
            await _rlv.ProcessMessage("@fly=n", _sender.Id, _sender.Name);

            Assert.True(await _rlv.ProcessMessage("@fly=force", _sender.Id, _sender.Name));
            _actionCallbacks.Verify(e => e.SetFlyingAsync(true, It.IsAny<CancellationToken>()), Times.Once);
        }
    }
}
