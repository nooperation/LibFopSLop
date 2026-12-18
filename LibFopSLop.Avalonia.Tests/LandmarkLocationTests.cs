using System.Numerics;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class LandmarkLocationTests
    {
        [Fact]
        public void LandmarkNameIsTheParcelOrTheRegionCappedAt100Characters()
        {
            Assert.Equal("Welcome Area", MainViewModel.LandmarkLocationName("Welcome Area", "Ahern"));
            Assert.Equal("Ahern", MainViewModel.LandmarkLocationName(string.Empty, "Ahern"));
            Assert.Equal(100, MainViewModel.LandmarkLocationName(new string('p', 140), "Ahern").Length);
        }

        [Fact]
        public void DescriptionUsesTheFullLocationFormat()
        {
            Assert.Equal(
                "Welcome Area, Ahern (8, 10, 41) - General",
                MainViewModel.LandmarkLocationDescription("Welcome Area", "Ahern", new Vector3(7.6f, 9.5f, 40.6f), Vector3.Zero, 13));
            Assert.Equal(
                "Ahern (8, 10, 41)",
                MainViewModel.LandmarkLocationDescription(null, "Ahern", new Vector3(8, 10, 41), Vector3.Zero, 0));
        }

        [Fact]
        public void CoordinatesAreCoarsenedAtWalkingAndFlyingSpeeds()
        {
            var position = new Vector3(127, 131, 22);
            Assert.Equal("Dore (126, 130, 22) - Moderate", MainViewModel.LandmarkLocationDescription(null, "Dore", position, new Vector3(2, 0, 0), 21));
            Assert.Equal("Dore (124, 128, 22) - Adult", MainViewModel.LandmarkLocationDescription(null, "Dore", position, new Vector3(0, 7, 0), 42));
        }
    }
}
