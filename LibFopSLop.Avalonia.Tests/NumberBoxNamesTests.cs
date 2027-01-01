using System.Text.RegularExpressions;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class NumberBoxNamesTests
    {
        [Theory]
        [InlineData(null, 1, 100, "From 1 to 100.")]
        [InlineData("In metres.", 1, 64, "In metres. From 1 to 64.")]
        public void TheLimitsAreSaid(string? help, int least, int most, string expected)
        {
            Assert.Equal(expected, NumberBoxNames.Help(help, least, most));
        }

        [Fact]
        public void ALimitThatIsNotSetIsNotSaid()
        {
            Assert.Equal("At least 0.", NumberBoxNames.Help(null, 0, decimal.MaxValue));
            Assert.Equal("At most 5.", NumberBoxNames.Help(null, decimal.MinValue, 5));
            Assert.Equal("Seconds.", NumberBoxNames.Help("Seconds.", decimal.MinValue, decimal.MaxValue));
        }

        [Fact]
        public void EveryNumberBoxAndSliderHasAName()
        {
            var control = new Regex("""<(?:NumericUpDown|Slider)\b(?:[^>"]|"[^"]*")*>""");
            var unnamed = WindowFiles.All()
                .SelectMany(file => control.Matches(File.ReadAllText(file)).Select(match => (File: Path.GetFileName(file), match.Value)))
                .Where(found => found.Value.Contains("AutomationProperties.Name=", StringComparison.Ordinal) == false);
            Assert.Empty(unnamed);
        }
    }
}
