using LibFopSLop.Avalonia.ViewModels;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class TrackerTests
    {
        [Fact]
        public void TrackingDistanceUsesTheOfficialZAttenuation()
        {
            // getDistanceToDestination: location 0.5, landmark 1.0, avatar 0 (lltracker.cpp:191,214,262).
            var location = new WorldTrackingTarget(WorldTrackingKind.Location, "p", 100, 100, 40, Guid.Empty);
            var landmark = location with { Kind = WorldTrackingKind.Landmark };
            var avatar = location with { Kind = WorldTrackingKind.Avatar, AvatarId = Guid.NewGuid() };
            Assert.Equal(5.0, MainViewModel.TrackingDistance(location, 100, 100, 30), 6);
            Assert.Equal(10.0, MainViewModel.TrackingDistance(landmark, 100, 100, 30), 6);
            Assert.Equal(0.0, MainViewModel.TrackingDistance(avatar, 100, 100, 30), 6);
            Assert.Equal(5.0, MainViewModel.TrackingDistance(avatar, 103, 104, -500), 6);
        }
    }
}
