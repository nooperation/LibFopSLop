namespace LibFopSLop.Rlv.Tests
{
    public class RlvChatFilterTests : RestrictionsBase
    {
        private Task Send(string command)
        {
            return _rlv.ProcessMessage(command, _sender.Id, _sender.Name);
        }

        [Fact]
        public void UnrestrictedChatPassesUnchanged()
        {
            var result = _rlv.Chat.FilterOutgoing("Hello there", RlvChatVolume.Shout, 0);

            Assert.True(result.Send);
            Assert.Equal("Hello there", result.Text);
            Assert.Equal(RlvChatVolume.Shout, result.Volume);
            Assert.Empty(result.RedirectChannels);
        }

        [Theory]
        [InlineData("Hello there", "...")]
        [InlineData("((out of character))", "((out of character))")]
        [InlineData("/ao on", "/ao on")]
        [InlineData("/a very long command", "...")]
        [InlineData("/me waves.  Then says a lot more", "/me waves.")]
        [InlineData("/me walks slowly across the room", "/me walks slowly acr")]
        [InlineData("/me says \"hi\"", "...")]
        [InlineData("/me nods - then leaves", "...")]
        public async Task SendChatRestrictionFiltersPublicChat(string typed, string sent)
        {
            await Send("@sendchat=n");

            var result = _rlv.Chat.FilterOutgoing(typed, RlvChatVolume.Normal, 0);

            Assert.True(result.Send);
            Assert.Equal(sent, result.Text);
        }

        [Fact]
        public async Task EmoteExceptionLiftsTheTruncation()
        {
            await Send("@sendchat=n,emote=add");

            var result = _rlv.Chat.FilterOutgoing("/me walks slowly across the room", RlvChatVolume.Normal, 0);

            Assert.Equal("/me walks slowly across the room", result.Text);
        }

        [Fact]
        public async Task EmoteExceptionAloneDoesNotBlockEmotes()
        {
            await Send("@emote=add");

            Assert.True(_rlv.Permissions.CanChat(0, "/me waves"));
            Assert.Equal("/me waves at everyone in the room", _rlv.Chat.FilterOutgoing("/me waves at everyone in the room", RlvChatVolume.Normal, 0).Text);
        }

        [Fact]
        public async Task SendChatRestrictionLeavesScriptChannelsAlone()
        {
            await Send("@sendchat=n");

            var result = _rlv.Chat.FilterOutgoing("Hello there", RlvChatVolume.Normal, 5);

            Assert.True(result.Send);
            Assert.Equal("Hello there", result.Text);
        }

        [Fact]
        public async Task SendChannelRestrictionBlocksOtherChannels()
        {
            await Send("@sendchannel=n,sendchannel:8=add");

            Assert.False(_rlv.Chat.FilterOutgoing("menu", RlvChatVolume.Normal, 5).Send);
            Assert.True(_rlv.Chat.FilterOutgoing("menu", RlvChatVolume.Normal, 8).Send);
            Assert.True(_rlv.Chat.FilterOutgoing("Hello", RlvChatVolume.Normal, 0).Send);
        }

        [Fact]
        public async Task RedirectedChatGoesToTheChannelsOnly()
        {
            await Send("@redirchat:11=add,redirchat:12=add");

            var result = _rlv.Chat.FilterOutgoing("Hello there", RlvChatVolume.Normal, 0);

            Assert.False(result.Send);
            Assert.Equal([11, 12], result.RedirectChannels.OrderBy(n => n));
            Assert.Equal("Hello there", result.RedirectText);
        }

        [Fact]
        public async Task RedirectedChatDoesNotTakeEmotesOrOutOfCharacterText()
        {
            await Send("@redirchat:11=add");

            Assert.True(_rlv.Chat.FilterOutgoing("/me waves", RlvChatVolume.Normal, 0).Send);
            Assert.True(_rlv.Chat.FilterOutgoing("((brb))", RlvChatVolume.Normal, 0).Send);
        }

        [Fact]
        public async Task RedirectedEmotesGoToTheirOwnChannels()
        {
            await Send("@rediremote:21=add");

            var emote = _rlv.Chat.FilterOutgoing("/me waves", RlvChatVolume.Normal, 0);
            var chat = _rlv.Chat.FilterOutgoing("Hello there", RlvChatVolume.Normal, 0);

            Assert.False(emote.Send);
            Assert.Equal([21], emote.RedirectChannels);
            Assert.True(chat.Send);
        }

        [Theory]
        [InlineData("@chatnormal=n", RlvChatVolume.Shout, RlvChatVolume.Whisper)]
        [InlineData("@chatnormal=n", RlvChatVolume.Normal, RlvChatVolume.Whisper)]
        [InlineData("@chatshout=n", RlvChatVolume.Shout, RlvChatVolume.Normal)]
        [InlineData("@chatshout=n", RlvChatVolume.Whisper, RlvChatVolume.Whisper)]
        [InlineData("@chatwhisper=n", RlvChatVolume.Whisper, RlvChatVolume.Normal)]
        public async Task VolumeIsClamped(string command, RlvChatVolume typed, RlvChatVolume sent)
        {
            await Send(command);

            Assert.Equal(sent, _rlv.Chat.FilterOutgoing("Hello there", typed, 0).Volume);
        }

        [Fact]
        public async Task RestrictedListenerSeesEllipsis()
        {
            var speaker = new Guid("11111111-1111-4111-8111-111111111111");
            var friend = new Guid("22222222-2222-4222-8222-222222222222");
            await Send($"@recvchat=n,recvchat:{friend}=add,recvemote=n");

            Assert.Equal("...", _rlv.Chat.FilterIncoming("Hello there", speaker));
            Assert.Equal("Hello there", _rlv.Chat.FilterIncoming("Hello there", friend));
            Assert.Equal("/me ...", _rlv.Chat.FilterIncoming("/me waves", speaker));
            Assert.Equal("((brb))", _rlv.Chat.FilterIncoming("((brb))", speaker));
        }
    }
}
