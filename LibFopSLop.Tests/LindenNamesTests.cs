using LibFopSLop.Client;

namespace LibFopSLop.Tests
{
    public sealed class LindenNamesTests
    {
        [Theory]
        [InlineData("Philip Linden", true)]
        [InlineData("philip.linden", true)]
        [InlineData("Linden Resident", false)]
        [InlineData("Linden", false)]
        [InlineData("Some Lindenfan", false)]
        [InlineData("", false)]
        public void OnlyTheLastNameCounts(string name, bool expected) =>
            Assert.Equal(expected, LindenNames.IsLinden(name));
    }
}
