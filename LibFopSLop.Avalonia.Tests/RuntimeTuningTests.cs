using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class RuntimeTuningTests
    {
        [Theory]
        // The environment variable wins, and the runtime reads it as a number: zero is off, anything else on.
        [InlineData("0", true, false)]
        [InlineData("00", true, false)]
        [InlineData("1", false, true)]
        [InlineData(" 1 ", false, true)]
        // Without it the value built into the runtime configuration applies.
        [InlineData(null, false, false)]
        [InlineData("", false, false)]
        [InlineData(null, true, true)]
        public void TheEnvironmentOverridesTheConfiguredPgoSetting(string? environment, bool configured, bool expected)
        {
            Assert.Equal(expected, RuntimeTuning.ResolveTieredPgo(environment, configured));
            Assert.Equal(expected, RuntimeTuning.ResolveTieredPgo(environment, configured ? "true" : "false"));
        }

        [Fact]
        public void AnUnconfiguredRuntimeHasPgoOn()
        {
            Assert.True(RuntimeTuning.ResolveTieredPgo(null, null));
        }

        [Fact]
        public void TheViewerProjectTurnsDynamicPgoOff()
        {
            // The measured reason is in the project file; a silent revert would bring the cold-start hitches back.
            var directory = AppContext.BaseDirectory;
            string? project = null;
            for (var current = new DirectoryInfo(directory); current != null && project == null; current = current.Parent)
            {
                var candidate = Path.Combine(current.FullName, "LibFopSLop.Avalonia", "LibFopSLop.Avalonia.csproj");
                if (File.Exists(candidate))
                {
                    project = candidate;
                }
            }

            Assert.NotNull(project);
            Assert.Contains("<TieredPGO>false</TieredPGO>", File.ReadAllText(project));
        }
    }
}
