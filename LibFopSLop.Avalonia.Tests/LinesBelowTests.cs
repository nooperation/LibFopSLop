using LibFopSLop.Avalonia.Models;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class LinesBelowTests
    {
        [Fact]
        public void NamesUpToTwoPeople()
        {
            var lines = new LinesBelow();
            Assert.Equal(string.Empty, lines.Text);
            lines.Add("Alex");
            Assert.Equal("1 new message from Alex", lines.Text);
            lines.Add("Alex");
            lines.Add("Sam");
            Assert.Equal("3 new messages from Alex and Sam", lines.Text);
            lines.Add("Kim");
            lines.Add("Alex");
            Assert.Equal("5 new messages", lines.Text);
            lines.Clear();
            lines.Add(string.Empty);
            Assert.Equal("1 new message", lines.Text);
        }
    }
}
