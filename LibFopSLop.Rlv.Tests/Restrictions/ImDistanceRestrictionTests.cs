namespace LibFopSLop.Rlv.Tests.Restrictions
{
    /// <summary>The <c>&lt;min&gt;[;&lt;max&gt;]</c> distance options of <c>@recvim</c>, <c>@sendim</c> and <c>@startim</c>.</summary>
    public class ImDistanceRestrictionTests : RestrictionsBase
    {
        private static readonly Guid Holder = new("11111111-1111-4111-8111-111111111111");
        private static readonly Guid SecondHolder = new("22222222-2222-4222-8222-222222222222");
        private static readonly Guid Resident = new("55555555-5555-4555-8555-555555555555");

        [Fact]
        public async Task MinimumOnly_BlocksNearbyAndAllowsFarAndOutOfView()
        {
            await _rlv.ProcessMessage("@recvim:20=n", Holder, "Holder");

            Assert.False(_rlv.Permissions.CanReceiveIM("hi", Resident, null, 5.0f));
            Assert.True(_rlv.Permissions.CanReceiveIM("hi", Resident, null, 25.0f));
            Assert.True(_rlv.Permissions.CanReceiveIM("hi", Resident, null, null));
        }

        [Fact]
        public async Task MinimumAndMaximum_AllowOnlyTheRangeBetween()
        {
            await _rlv.ProcessMessage("@sendim:5;30=n", Holder, "Holder");

            Assert.False(_rlv.Permissions.CanSendIM("hi", Resident, null, 2.0f));
            Assert.True(_rlv.Permissions.CanSendIM("hi", Resident, null, 10.0f));
            Assert.False(_rlv.Permissions.CanSendIM("hi", Resident, null, 40.0f));
            Assert.False(_rlv.Permissions.CanSendIM("hi", Resident, null, null));
        }

        [Fact]
        public async Task SeveralObjects_TakeTheLargestMinimumAndSmallestMaximum()
        {
            await _rlv.ProcessMessage("@startim:5;50=n", Holder, "Holder");
            await _rlv.ProcessMessage("@startim:10;30=n", SecondHolder, "Second");

            Assert.False(_rlv.Permissions.CanStartIM(Resident, 7.0f));
            Assert.True(_rlv.Permissions.CanStartIM(Resident, 20.0f));
            Assert.False(_rlv.Permissions.CanStartIM(Resident, 40.0f));
        }

        [Fact]
        public async Task PlainRestriction_StillBlocksOutsideTheRange()
        {
            await _rlv.ProcessMessage("@recvim=n", Holder, "Holder");
            await _rlv.ProcessMessage("@recvim:20=n", SecondHolder, "Second");

            Assert.False(_rlv.Permissions.CanReceiveIM("hi", Resident, null, 5.0f));
            Assert.True(_rlv.Permissions.CanReceiveIM("hi", Resident, null, 25.0f));

            // Groups have no distance
            Assert.False(_rlv.Permissions.CanReceiveIM("hi", Guid.NewGuid(), "Some Group", null));
        }

        [Fact]
        public async Task Removing_TheDistanceLiftsTheRestriction()
        {
            await _rlv.ProcessMessage("@recvim:20=n", Holder, "Holder");
            await _rlv.ProcessMessage("@recvim:20=y", Holder, "Holder");

            Assert.True(_rlv.Permissions.CanReceiveIM("hi", Resident, null, 5.0f));
        }

        [Fact]
        public async Task SwappingAMinimumForARange_InOneLine()
        {
            await _rlv.ProcessMessage("@recvim:60=n", Holder, "Holder");
            Assert.False(_rlv.Permissions.CanReceiveIM("hi", Resident, null, 2.0f));

            await _rlv.ProcessMessage("@recvim:60=y,recvim:0;60=n", Holder, "Holder");
            Assert.Single(_rlv.Restrictions.GetRestrictionsByType(RlvRestrictionType.RecvIm));
            Assert.True(_rlv.Permissions.CanReceiveIM("hi", Resident, null, 2.0f));
        }

        [Fact]
        public async Task NameTags_ShowWithinTheSmallestDistanceAndForExceptions()
        {
            await _rlv.ProcessMessage("@shownametags:20=n", Holder, "Holder");
            await _rlv.ProcessMessage("@shownametags:10=n", SecondHolder, "Second");

            Assert.True(_rlv.Permissions.CanShowNameTags(Resident, 5.0f));
            Assert.False(_rlv.Permissions.CanShowNameTags(Resident, 15.0f));
            Assert.False(_rlv.Permissions.CanShowNameTags(Resident, null));
            Assert.False(_rlv.Permissions.CanShowNameTags(null));

            await _rlv.ProcessMessage($"@shownametags:{Resident}=add", Holder, "Holder");
            await _rlv.ProcessMessage($"@shownametags:{Resident}=add", SecondHolder, "Second");
            Assert.True(_rlv.Permissions.CanShowNameTags(Resident, 15.0f));
        }

        [Fact]
        public async Task NameTags_WithoutDistanceHideEveryTag()
        {
            await _rlv.ProcessMessage("@shownametags=n", Holder, "Holder");

            Assert.False(_rlv.Permissions.CanShowNameTags(Resident, 0.5f));
        }

        [Theory]
        [InlineData("@recvim:-1=n")]
        [InlineData("@sendim:1;2;3=n")]
        [InlineData("@startim:abc=n")]
        public async Task BadDistances_AreRefused(string command)
        {
            await _rlv.ProcessMessage(command, Holder, "Holder");

            Assert.True(_rlv.Permissions.CanReceiveIM("hi", Resident, null, 5.0f));
            Assert.True(_rlv.Permissions.CanSendIM("hi", Resident, null, 5.0f));
            Assert.True(_rlv.Permissions.CanStartIM(Resident, 5.0f));
        }
    }
}
