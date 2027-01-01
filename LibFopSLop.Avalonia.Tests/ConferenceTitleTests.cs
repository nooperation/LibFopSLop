using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ConferenceTitleTests
    {
        [Theory]
        [InlineData("", "")]
        [InlineData("Ann (ann.example)", "Ann")]
        [InlineData("Ann (ann.example)|Bob Sample", "Ann and Bob Sample")]
        [InlineData("Ann|Bob|Cleo", "Ann, Bob and Cleo")]
        [InlineData("Ann|Bob|Cleo|Dan", "Ann, Bob and 2 more")]
        [InlineData("(odd)|Bob", "(odd) and Bob")]
        public void ItIsCalledAfterThePeopleInIt(string names, string expected) =>
            Assert.Equal(expected, ConferenceTitle.Of(names.Split('|')));
    }
}
