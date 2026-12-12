using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ChatChannelParserTests
    {
        [Theory]
        [InlineData("/20 hi", 20, "hi")]
        [InlineData("/20hi", 20, "hi")]
        [InlineData("/-5 hi", -5, "hi")]
        [InlineData("/20    hi", 20, "hi")]
        [InlineData("/0 hi", 0, "hi")]
        [InlineData("hello", 0, "hello")]
        [InlineData("/help", 0, "/help")]
        [InlineData("/ 20 hi", 0, "/ 20 hi")]
        [InlineData("/- hi", 0, "/- hi")]
        [InlineData("/", 0, "/")]
        public void StripsTheOfficialSpecialChannelForms(string input, int expectedChannel, string expectedText)
        {
            var lastChannel = 0;
            var text = ChatChannelParser.Strip(input, ref lastChannel, out var channel);
            Assert.Equal(expectedChannel, channel);
            Assert.Equal(expectedText, text);
        }

        [Fact]
        public void DoubleSlashRepeatsTheLastExplicitChannel()
        {
            var lastChannel = 0;
            Assert.Equal("first", ChatChannelParser.Strip("//first", ref lastChannel, out var initial));
            Assert.Equal(0, initial);

            Assert.Equal("second", ChatChannelParser.Strip("/30 second", ref lastChannel, out var explicitChannel));
            Assert.Equal(30, explicitChannel);
            Assert.Equal(30, lastChannel);

            Assert.Equal("third", ChatChannelParser.Strip("//third", ref lastChannel, out var repeatedChannel));
            Assert.Equal(30, repeatedChannel);

            // An explicit "/0" updates the repeat channel too.
            ChatChannelParser.Strip("/0 zero", ref lastChannel, out _);
            ChatChannelParser.Strip("//again", ref lastChannel, out var zeroChannel);
            Assert.Equal(0, zeroChannel);
        }
    }
}
