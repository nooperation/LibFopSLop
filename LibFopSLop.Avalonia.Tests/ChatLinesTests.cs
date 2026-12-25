using Avalonia.Media;
using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ChatLinesTests
    {
        private static ChatLine Line(params string[] parts)
        {
            var line = new ChatLine();
            foreach (var part in parts)
            {
                line.Add(part, Brushes.Black);
            }

            return line;
        }

        private static ChatLines With(params string[] texts)
        {
            var lines = new ChatLines();
            lines.SetLines(texts.Select(static text => Line(text)), keepSelection: false);
            return lines;
        }

        [Fact]
        public void PartsJoinToOneText()
        {
            var line = Line("Alex", ": ", string.Empty, "hello");
            Assert.Equal("Alex: hello", line.Text);
            Assert.Equal([(0, 4), (4, 2), (6, 5)], line.Parts.Select(static part => (part.Start, part.Length)));
        }

        [Fact]
        public void SelectionRunsAcrossLinesInEitherDirection()
        {
            var lines = With("first", "second", "third");
            Assert.False(lines.HasSelection);
            lines.Select(new ChatPlace(2, 2), new ChatPlace(0, 3));
            Assert.Equal("st\nsecond\nth", lines.SelectedText);
            Assert.Equal(new ChatPlace(0, 3), lines.SelectionStart);
            lines.SelectAll();
            Assert.Equal("first\nsecond\nthird", lines.SelectedText);
        }

        [Fact]
        public void TheSelectionStaysOnItsTextWhenTheOldestLineGoes()
        {
            var lines = With("first", "second", "third");
            lines.Select(new ChatPlace(1, 0), new ChatPlace(2, 5));
            lines.RemoveFirst();
            Assert.Equal("second\nthird", lines.SelectedText);
            lines.Add(Line("fourth"));
            Assert.Equal("second\nthird", lines.SelectedText);
            lines.RemoveFirst();
            Assert.Equal("third", lines.SelectedText);
            lines.RemoveFirst();
            Assert.False(lines.HasSelection);
        }

        [Fact]
        public void AShorterLineKeepsTheSelectionInside()
        {
            var lines = With("first", "second");
            lines.SelectAll();
            lines.Replace(1, Line("2nd"));
            Assert.Equal("first\n2nd", lines.SelectedText);
            lines.SetLines([Line("one")], keepSelection: true);
            Assert.Equal("one", lines.SelectedText);
            lines.SetLines([], keepSelection: true);
            Assert.Equal(string.Empty, lines.SelectedText);
            lines.SelectAll();
            Assert.False(lines.HasSelection);
        }

        [Theory]
        [InlineData("say hello, you", 5, 4, 9)]
        [InlineData("say hello, you", 9, 9, 10)]
        [InlineData("say  hello", 3, 3, 5)]
        [InlineData("word", 4, 0, 4)]
        [InlineData("", 0, 0, 0)]
        public void ADoubleClickFindsTheWord(string text, int offset, int start, int end) => Assert.Equal((start, end), ChatLines.WordAt(text, offset));
    }
}
