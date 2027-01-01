using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class TypeAheadTests
    {
        private static readonly DateTime s_start = new(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        private static readonly string[] s_rows = ["Animations", "Body Parts", "Boots", "Émile", "[LOVERS LANE]", "bodysuit", "--- new ---", "\U0001F338Rose"];

        [Fact]
        public void LettersTypedTogetherMakeAWord()
        {
            var typing = new TypeAhead();
            Assert.Equal(1, typing.Find("b", s_rows, 0, s_start));
            Assert.Equal(1, typing.Find("o", s_rows, 1, s_start.AddSeconds(0.3)));
            Assert.Equal(2, typing.Find("o", s_rows, 1, s_start.AddSeconds(0.6)));
        }

        [Fact]
        public void TheSameLetterAgainGoesToTheNextRow()
        {
            var typing = new TypeAhead();
            var now = s_start;
            var current = -1;
            foreach (var expected in new[] { 1, 2, 5, 1 })
            {
                current = typing.Find("B", s_rows, current, now);
                now = now.AddSeconds(0.2);
                Assert.Equal(expected, current);
            }
        }

        [Fact]
        public void ALetterThatFitsNothingIsForgotten()
        {
            var typing = new TypeAhead();
            Assert.Equal(1, typing.Find("b", s_rows, 0, s_start));
            Assert.Equal(-1, typing.Find("x", s_rows, 1, s_start.AddSeconds(0.2)));
            Assert.Equal(1, typing.Find("o", s_rows, 1, s_start.AddSeconds(0.4)));
        }

        [Fact]
        public void AfterAPauseANewWordBegins()
        {
            var typing = new TypeAhead();
            Assert.Equal(1, typing.Find("b", s_rows, 0, s_start));
            Assert.True(typing.IsGoingOn(s_start.AddSeconds(1)));
            Assert.False(typing.IsGoingOn(s_start.AddSeconds(2)));
            Assert.Equal(0, typing.Find("a", s_rows, 1, s_start.AddSeconds(2)));
        }

        [Theory]
        [InlineData("e", 3)]
        [InlineData("lov", 4)]
        [InlineData("[l", 4)]
        [InlineData("new", 6)]
        [InlineData("-", 6)]
        [InlineData("rose", 7)]
        [InlineData("body p", 1)]
        [InlineData(" ", -1)]
        [InlineData("\r", -1)]
        [InlineData("", -1)]
        public void AccentsAndDecorationsDoNotMatter(string typed, int expected)
        {
            Assert.Equal(expected, new TypeAhead().Find(typed, s_rows, -1, s_start));
        }

        [Fact]
        public void EveryListHasRowsWithWordsToFind()
        {
            var types = typeof(TypeAhead).Assembly.GetTypes().Concat(typeof(App).Assembly.GetTypes()).Where(static type => type.IsClass || type.IsValueType).ToLookup(static type => type.Name);
            var rows = WindowFiles.RowTypes().ToArray();
            Assert.InRange(rows.Length, 60, 300);
            Assert.Empty(rows.Where(row => row.Type != "String" && types[row.Type].Any(TypeAhead.HasWords) == false));
        }
    }
}
