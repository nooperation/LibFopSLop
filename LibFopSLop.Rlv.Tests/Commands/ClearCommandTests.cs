namespace LibFopSLop.Rlv.Tests.Commands
{
    public class ClearCommandTests : RestrictionsBase
    {
        #region @Clear

        [Fact]
        public async Task Clear()
        {
            await _rlv.ProcessMessage("@tploc=n", _sender.Id, _sender.Name);
            await _rlv.ProcessMessage("@tplm=n", _sender.Id, _sender.Name);
            await _rlv.ProcessMessage("@unsit=n", _sender.Id, _sender.Name);
            await _rlv.ProcessMessage("@fly=n", _sender.Id, _sender.Name);

            await _rlv.ProcessMessage("@clear", _sender.Id, _sender.Name);

            var restrictions = _rlv.Restrictions.FindRestrictions();
            Assert.Empty(restrictions);
        }

        [Fact]
        public async Task Clear_CaseInSensitive()
        {
            await _rlv.ProcessMessage("@tploc=n", _sender.Id, _sender.Name);
            await _rlv.ProcessMessage("@tplm=n", _sender.Id, _sender.Name);
            await _rlv.ProcessMessage("@unsit=n", _sender.Id, _sender.Name);
            await _rlv.ProcessMessage("@fly=n", _sender.Id, _sender.Name);

            await _rlv.ProcessMessage("@cLEaR", _sender.Id, _sender.Name);

            var restrictions = _rlv.Restrictions.FindRestrictions();
            Assert.Empty(restrictions);
        }

        [Fact]
        public async Task Clear_SenderBased()
        {
            var sender2 = new RlvObject("Sender 2", new Guid("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"));

            await _rlv.ProcessMessage("@tploc=n", _sender.Id, _sender.Name);
            await _rlv.ProcessMessage("@tplm=n", _sender.Id, _sender.Name);
            await _rlv.ProcessMessage("@unsit=n", sender2.Id, sender2.Name);
            await _rlv.ProcessMessage("@fly=n", sender2.Id, sender2.Name);

            await _rlv.ProcessMessage("@clear", sender2.Id, sender2.Name);

            Assert.False(_rlv.Permissions.CanTpLoc());
            Assert.False(_rlv.Permissions.CanTpLm());
            Assert.True(_rlv.Permissions.CanUnsit());
            Assert.True(_rlv.Permissions.CanFly());
        }

        [Fact]
        public async Task Clear_Filtered()
        {
            await _rlv.ProcessMessage("@tploc=n", _sender.Id, _sender.Name);
            await _rlv.ProcessMessage("@tplm=n", _sender.Id, _sender.Name);
            await _rlv.ProcessMessage("@unsit=n", _sender.Id, _sender.Name);
            await _rlv.ProcessMessage("@fly=n", _sender.Id, _sender.Name);

            await _rlv.ProcessMessage("@clear=tp", _sender.Id, _sender.Name);

            Assert.True(_rlv.Permissions.CanTpLoc());
            Assert.True(_rlv.Permissions.CanTpLm());
            Assert.False(_rlv.Permissions.CanUnsit());
            Assert.False(_rlv.Permissions.CanFly());
        }
        [Fact]
        public async Task Clear_FilteredByOption()
        {
            var friend = new Guid("11111111-1111-4111-8111-111111111111");
            var other = new Guid("22222222-2222-4222-8222-222222222222");
            await _rlv.ProcessMessage("@tplure=n", _sender.Id, _sender.Name);
            await _rlv.ProcessMessage($"@tplure:{friend}=add", _sender.Id, _sender.Name);
            await _rlv.ProcessMessage($"@tplure:{other}=add", _sender.Id, _sender.Name);

            // The filter is matched against "behaviour:option", so one exception can be taken back by its key
            await _rlv.ProcessMessage($"@clear={friend}", _sender.Id, _sender.Name);

            Assert.False(_rlv.Permissions.CanTPLure(friend));
            Assert.True(_rlv.Permissions.CanTPLure(other));
            Assert.False(_rlv.Permissions.CanTPLure(null));
        }
        #endregion
    }
}
