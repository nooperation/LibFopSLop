using LibFopSLop.Avalonia.ViewModels;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldSettlingTests
    {
        [Theory]
        // A new region: a second and a half without another object
        [InlineData(3.0, 1.4, false, false)]
        [InlineData(3.0, 1.5, false, true)]
        // Known objects that can be drawn: a quarter of a second
        [InlineData(0.9, 0.2, true, false)]
        [InlineData(0.9, 0.25, true, true)]
        // Never longer than allowed
        [InlineData(9.9, 0.0, false, false)]
        [InlineData(10.0, 0.0, false, true)]
        public void TheCoverGoesWhenNoMoreObjectsCome(double elapsed, double quiet, bool isBuilt, bool isOver)
        {
            Assert.Equal(isOver, WorldSettling.IsOver(TimeSpan.FromSeconds(elapsed), TimeSpan.FromSeconds(quiet), TimeSpan.FromSeconds(10), isBuilt));
        }
    }
}
