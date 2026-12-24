using LibFopSLop.Rlv.Tests.Mocking;

namespace LibFopSLop.Rlv.Tests.Queries
{
    public class VersionQueryTests : RestrictionsBase
    {
        #region @version Manual
        [Fact]
        public async Task ManualVersion()
        {
            _rlv.EnableInstantMessageProcessing = true;

            await _rlv.ProcessInstantMessage("@version", _sender.Id);

            _actionCallbacks.Verify(c =>
                c.SendInstantMessageAsync(_sender.Id, RlvService.RLVVersion, It.IsAny<CancellationToken>()),
                Times.Once);

            _actionCallbacks.VerifyNoOtherCalls();
        }
        #endregion

        #region @version=<channel_number>
        [Theory]
        [InlineData("@version", 1234, RlvService.RLVVersion)]
        [InlineData("@versionnew", 1234, RlvService.RLVVersion)]
        [InlineData("@versionnum", 1234, RlvService.RLVVersionNum)]
        [InlineData("@versionnum:impl", 1234, RlvService.RLVImplVersionNum)]
        [InlineData("@versionnum:other", 1234, "")]
        public async Task CheckVersions(string command, int channel, string expectedResponse)
        {
            var actual = _actionCallbacks.RecordReplies();

            await _rlv.ProcessMessage($"{command}={channel}", _sender.Id, _sender.Name);

            var expected = new List<(int Channel, string Text)>
            {
                (1234, expectedResponse),
            };

            Assert.Equal(expected, actual);
        }
        #endregion

        [Fact]
        public void VersionNumberMatchesTheReportedSpecificationVersion()
        {
            // v3.4.3 is reported as major, then minor, patch and build in two digits each
            Assert.Contains("v3.4.3 ", RlvService.RLVVersion);
            Assert.Equal("3040300", RlvService.RLVVersionNum);
        }
    }
}
