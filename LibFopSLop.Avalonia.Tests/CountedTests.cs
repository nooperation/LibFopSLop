using System.Globalization;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class CountedTests
    {
        [Fact]
        public void OneIsNotSeveral()
        {
            Assert.Equal("0 friends", Counted.Of(0, "friend"));
            Assert.Equal("1 friend", Counted.Of(1, "friend"));
            Assert.Equal("2 people", Counted.Of(2, "person", "people"));
            Assert.Equal($"{1234.ToString("N0", CultureInfo.CurrentCulture)} items", Counted.Of(1234, "item"));
        }
    }
}
