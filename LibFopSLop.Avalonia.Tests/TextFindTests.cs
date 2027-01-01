using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class TextFindTests
    {
        private static string Marked(string text, string wanted) =>
            string.Concat(TextFind.Split(text, wanted).Select(static part => part.IsFound ? $"[{part.Text}]" : part.Text));

        [Theory]
        [InlineData("See you at the Café", "cafe", "See you at the [Café]")]
        [InlineData("see you at the cafe", "CAFÉ", "see you at the [cafe]")]
        [InlineData("no, No, NO", "no", "[no], [No], [NO]")]
        [InlineData("anana", "ana", "[ana]na")]
        [InlineData("hello", "bye", "hello")]
        [InlineData("50% (a+b)", "% (a", "50[% (a]+b)")]
        public void EveryPlaceIsShown(string text, string wanted, string marked)
        {
            Assert.Equal(marked, Marked(text, wanted));
            Assert.Equal(marked.Contains('['), TextFind.Has(text, wanted));
        }

        [Theory]
        [InlineData("see you at the café", "cafe", "see you at the café")]
        [InlineData("first line\nsecond", "second", "first line second")]
        [InlineData("a long story that goes on and on until the very end comes", "end", "…the very end comes")]
        [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaab", "b", "…aaaaaaaaaaaaaaab")]
        public void AGlimpseHasThePlaceInIt(string text, string wanted, string glimpse) => Assert.Equal(glimpse, TextFind.Around(text, wanted));

        [Theory]
        [InlineData("")]
        [InlineData("\u0301")]
        [InlineData("\u200D")]
        public void NothingIsNowhere(string wanted)
        {
            Assert.False(TextFind.Has("hello", wanted));
            Assert.Equal("hello", Marked("hello", wanted));
        }

        [Fact]
        public void WhatIsTypedLosesTheRoomAroundIt()
        {
            Assert.Equal("the cafe", TextFind.Wanted("  the cafe "));
            Assert.Equal(string.Empty, TextFind.Wanted("  "));
            Assert.Equal(string.Empty, TextFind.Wanted(null));
        }

        [Fact]
        public void AnEmptyTextHasNoParts() => Assert.Empty(TextFind.Split(string.Empty, "a"));
    }
}
