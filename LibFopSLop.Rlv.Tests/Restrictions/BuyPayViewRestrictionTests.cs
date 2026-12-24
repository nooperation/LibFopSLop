namespace LibFopSLop.Rlv.Tests.Restrictions
{
    /// <summary><c>@buy</c>, <c>@pay</c>, <c>@viewtransparent</c>, <c>@viewwireframe</c>, <c>@showself</c> and <c>@showselfhead</c>.</summary>
    public class BuyPayViewRestrictionTests : RestrictionsBase
    {
        private static readonly Guid Holder = new("11111111-1111-4111-8111-111111111111");

        [Fact]
        public async Task Buy_BlocksBuyingAndPayingObjectsOnly()
        {
            await _rlv.ProcessMessage("@buy=n", Holder, "Holder");

            Assert.False(_rlv.Permissions.CanBuy());
            Assert.True(_rlv.Permissions.CanPay());

            await _rlv.ProcessMessage("@buy=y", Holder, "Holder");
            Assert.True(_rlv.Permissions.CanBuy());
        }

        [Fact]
        public async Task Pay_BlocksPayingResidentsOnly()
        {
            await _rlv.ProcessMessage("@pay=n", Holder, "Holder");

            Assert.False(_rlv.Permissions.CanPay());
            Assert.True(_rlv.Permissions.CanBuy());
        }

        [Fact]
        public async Task ViewModes_AreBlockedSeparately()
        {
            await _rlv.ProcessMessage("@viewtransparent=n", Holder, "Holder");
            Assert.False(_rlv.Permissions.CanViewTransparent());
            Assert.True(_rlv.Permissions.CanViewWireframe());

            await _rlv.ProcessMessage("@viewwireframe=n", Holder, "Holder");
            Assert.False(_rlv.Permissions.CanViewWireframe());
        }

        [Fact]
        public async Task ShowSelf_AlsoHidesTheHead()
        {
            await _rlv.ProcessMessage("@showselfhead=n", Holder, "Holder");
            Assert.True(_rlv.Permissions.CanShowSelf());
            Assert.False(_rlv.Permissions.CanShowSelfHead());

            await _rlv.ProcessMessage("@showselfhead=y,showself=n", Holder, "Holder");
            Assert.False(_rlv.Permissions.CanShowSelf());
            Assert.False(_rlv.Permissions.CanShowSelfHead());
        }

        [Theory]
        [InlineData("buy")]
        [InlineData("pay")]
        [InlineData("viewtransparent")]
        [InlineData("viewwireframe")]
        [InlineData("showself")]
        [InlineData("showselfhead")]
        public async Task Restrictions_AppearInGetStatusAndRefuseOptions(string name)
        {
            await _rlv.ProcessMessage($"@{name}:x=n", Holder, "Holder");
            Assert.Empty(_rlv.Restrictions.FindRestrictions());

            await _rlv.ProcessMessage($"@{name}=n", Holder, "Holder");
            Assert.Contains(_rlv.Restrictions.FindRestrictions(), restriction => restriction.ToCommandString() == name);
        }
    }
}
