using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class GroupCreationFormTests
    {
        [Theory]
        [InlineData("Boat", true)]
        [InlineData("  abc  ", false)]
        [InlineData("Café society", false)]
        [InlineData("This name is a little longer than 35", false)]
        public void OnlyNamesTheGridTakesPass(string name, bool isRight)
        {
            Assert.Equal(isRight, GroupCreationForm.Check(name, string.Empty, false, 3, 42) is null);
        }

        [Fact]
        public void TheContentHasToBeChosenAndTheGroupLimitCounts()
        {
            Assert.Contains("general or moderate", GroupCreationForm.Check("Boat club", string.Empty, null, 3, 42));
            Assert.Contains("allows 42", GroupCreationForm.Check("Boat club", string.Empty, true, 42, 42));
            Assert.Null(GroupCreationForm.Check("Boat club", string.Empty, true, 42, null));
        }

        [Theory]
        [InlineData(100, 7, false)]
        [InlineData(100, 100, true)]
        [InlineData(100, null, true)]
        [InlineData(null, 7, true)]
        public void ABalanceBelowTheFeeIsSaidFirst(int? cost, int? balance, bool isRight)
        {
            Assert.Equal(isRight, GroupCreationForm.Check("Boat club", string.Empty, true, 0, null, cost, balance) is null);
        }

        [Fact]
        public void TheCharterIsMeasuredInBytes()
        {
            Assert.Null(GroupCreationForm.Check("Boat club", new string('a', 1023), true, 0, null));
            Assert.Contains("charter", GroupCreationForm.Check("Boat club", new string('é', 600), true, 0, null));
        }

        [Fact]
        public void TheQuestionNamesThePriceOrSaysThatItIsNotKnown()
        {
            Assert.StartsWith("Creating “Boat club” costs L$100. You have L$167.", GroupCreationForm.Question(" Boat club ", 100, 167));
            Assert.Contains("did not say how much", GroupCreationForm.Question("Boat club", null, null));
        }
    }
}
