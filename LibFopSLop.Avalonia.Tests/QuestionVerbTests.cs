using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class QuestionVerbTests
    {
        [Theory]
        [InlineData("Leave Bad Coders?", "Leave")]
        [InlineData("Block resident", "Block")]
        [InlineData("Teleport request", "Teleport")]
        [InlineData("Permanently delete 3 items?", "Delete")]
        [InlineData("Permanently ", null)]
        [InlineData("Leaves are falling", null)]
        [InlineData("Are you sure?", null)]
        [InlineData("", null)]
        public void TheVerbIsTheFirstWordOfTheTitle(string title, string? verb) => Assert.Equal(verb, QuestionVerb.Of(title));
    }
}
