using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class PersonCardTextTests
    {
        [Theory]
        [InlineData("2019-03-12", "2026-03-11", "6 years in Second Life, since 12 March 2019")]
        [InlineData("2019-03-12", "2026-03-12", "Rez day today: 7 years in Second Life, since 12 March 2019")]
        [InlineData("2025-03-12", "2026-03-12", "Rez day today: 1 year in Second Life, since 12 March 2025")]
        [InlineData("2026-03-12", "2026-03-12", "New today in Second Life")]
        [InlineData("2026-03-10", "2026-03-12", "2 days in Second Life, since 10 March 2026")]
        public void TheAgeNamesTheDay(string since, string today, string expected)
        {
            Assert.Equal(expected, PersonCardText.Age(DateOnly.Parse(since), DateOnly.Parse(today)));
        }

        [Fact]
        public void ALeapDayCountsInOtherYears()
        {
            var since = new DateOnly(2020, 2, 29);
            Assert.True(PersonCardText.IsRezDay(since, new DateOnly(2023, 2, 28)));
            Assert.True(PersonCardText.IsRezDay(since, new DateOnly(2024, 2, 29)));
            Assert.False(PersonCardText.IsRezDay(since, new DateOnly(2024, 2, 28)));
        }

        [Fact]
        public void LongTextIsCutAtAWord()
        {
            Assert.Equal("one two", PersonCardText.Shorten(" one\r\n\r\n two ", 20));
            Assert.Equal("one two…", PersonCardText.Shorten("one two three", 10));
            Assert.Equal("aaaaaaaaaa…", PersonCardText.Shorten(new string('a', 30), 10));
            Assert.Equal("aaa…", PersonCardText.Shorten("aaa😀😀😀", 4));
            Assert.Equal(string.Empty, PersonCardText.Shorten(null, 10));
        }
    }
}
