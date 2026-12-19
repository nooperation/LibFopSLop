using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    /// <summary>EV1 local environment layering (LLEnvironment::setEnvironment(ENV_LOCAL, ...), llenvironment.cpp:1142-1286).</summary>
    public sealed class LocalEnvironmentTests
    {
        private static LlsdXml.Map Settings(string type, params (string Key, LlsdXml.Value Value)[] entries)
        {
            var map = new Dictionary<string, LlsdXml.Value> { ["type"] = new LlsdXml.Scalar<string>(type) };
            foreach (var (key, value) in entries)
            {
                map[key] = value;
            }

            return new LlsdXml.Map(map);
        }

        private static LlsdXml.Map Sky(string name) => Settings("sky", ("name", new LlsdXml.Scalar<string>(name)));

        private static LlsdXml.Map Water(string name) => Settings("water", ("name", new LlsdXml.Scalar<string>(name)));

        private static LlsdXml.Map Keyframe(string key) => new(new Dictionary<string, LlsdXml.Value>
        {
            ["key_keyframe"] = new LlsdXml.Scalar<double>(0),
            ["key_name"] = new LlsdXml.Scalar<string>(key),
        });

        private static LlsdXml.Map Day(string name) => Settings(
            "daycycle",
            ("name", new LlsdXml.Scalar<string>(name)),
            ("tracks", new LlsdXml.Array(new LlsdXml.Value[]
            {
                new LlsdXml.Array(new LlsdXml.Value[] { Keyframe("w") }),
                new LlsdXml.Array(new LlsdXml.Value[] { Keyframe("s") }),
            })),
            ("frames", new LlsdXml.Map(new Dictionary<string, LlsdXml.Value> { ["w"] = Water("dw"), ["s"] = Sky("ds") })));

        [Fact]
        public void SkyAndWaterAccumulateIntoTheLocalLayer()
        {
            var sky = Sky("sunset");
            var water = Water("depths");
            var afterSky = MainViewModel.LayerLocalSettings(sky, "sunset", null, null, null);
            Assert.Equal((null, sky, null), afterSky);
            var afterWater = MainViewModel.LayerLocalSettings(water, "depths", afterSky!.Value.Day, afterSky.Value.Sky, afterSky.Value.Water);
            Assert.Equal((null, sky, water), afterWater);
        }

        [Fact]
        public void DayCycleReplacesFixedSkyAndWaterWithDefaultTiming()
        {
            var layer = MainViewModel.LayerLocalSettings(Day("misty"), "Misty", null, Sky("s"), Water("w"));
            Assert.NotNull(layer);
            var (day, sky, water) = layer!.Value;
            Assert.Null(sky);
            Assert.Null(water);
            Assert.Equal("Misty", day!.Name);
            Assert.Equal(EnvironmentSettings.DefaultDayLength, day.DayLength);
            Assert.Equal(EnvironmentSettings.DefaultDayOffset, day.DayOffset);
        }

        [Fact]
        public void DayCycleKeepsThePreviousLocalDayTiming()
        {
            var first = MainViewModel.LayerLocalSettings(Day("a"), "a", null, null, null)!.Value.Day! with { DayLength = 7200, DayOffset = 3600 };
            var second = MainViewModel.LayerLocalSettings(Day("b"), "b", first, null, null)!.Value.Day!;
            Assert.Equal(7200, second.DayLength);
            Assert.Equal(3600, second.DayOffset);
        }

        [Fact]
        public void OtherSettingsTypesAreRejected()
        {
            Assert.Null(MainViewModel.LayerLocalSettings(Settings("material"), "m", null, null, null));
        }

        [Fact]
        public void ComposeReturnsTheLocalDayUntouchedWithoutFixedHalves()
        {
            var day = MainViewModel.LayerLocalSettings(Day("a"), "a", null, null, null)!.Value.Day;
            Assert.Same(day, MainViewModel.ComposeLocalEnvironment(day, null, null, shared: null, "a"));
            Assert.Null(MainViewModel.ComposeLocalEnvironment(null, null, null, shared: day, null));
        }

        [Fact]
        public void ComposeFixesOnlyTheAppliedHalfOverTheSharedDocument()
        {
            var shared = MainViewModel.LayerLocalSettings(Day("region"), "region", null, null, null)!.Value.Day;
            var composed = MainViewModel.ComposeLocalEnvironment(null, Sky("sunset"), null, shared, "sunset");
            Assert.NotNull(composed);
            Assert.Equal("sunset", composed!.Name);
            Assert.Contains(composed.Tracks, track => track.Keyframes.Any(keyframe => keyframe.KeyName == "$push-sky"));
            Assert.Contains(composed.Tracks, track => track.Keyframes.Any(keyframe => keyframe.KeyName == "w"));
            Assert.DoesNotContain(composed.Tracks, track => track.Keyframes.Any(keyframe => keyframe.KeyName == "$push-water"));
        }

        [Theory]
        [InlineData(0, EnvironmentItemKind.Sky)]
        [InlineData(1, EnvironmentItemKind.Water)]
        [InlineData(2, EnvironmentItemKind.DayCycle)]
        [InlineData(0x102, EnvironmentItemKind.DayCycle)]
        public void ItemKindIsTheLowFlagByte(int flags, EnvironmentItemKind kind)
        {
            var item = new InventoryItem(Guid.NewGuid(), Guid.Empty, "env", string.Empty, 56, 25, flags);
            Assert.True(MyEnvironmentsViewModel.IsSettingsItem(item));
            Assert.Equal(kind, MyEnvironmentsViewModel.KindOf(item));
        }

        [Fact]
        public void NonSettingsItemsAreNotListed()
        {
            Assert.False(MyEnvironmentsViewModel.IsSettingsItem(new InventoryItem(Guid.NewGuid(), Guid.Empty, "n", string.Empty, 7, 7, 0)));
        }
    }
}
