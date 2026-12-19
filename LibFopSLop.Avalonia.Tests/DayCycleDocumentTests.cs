using LibFopSLop.Avalonia.World;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class DayCycleDocumentTests
    {
        private static LlsdXml.Map Sky(float coverage) =>
            SettingsCodec.WithString(WorldSettingsEditorFields.Set(SettingsEditorKind.Sky, new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>()), "cloud_shadow", coverage), "type", "sky");

        private static LlsdXml.Map Water(float density) =>
            SettingsCodec.WithString(WorldSettingsEditorFields.Set(SettingsEditorKind.Water, new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>()), "water_fog_density", density), "type", "water");

        private static WorldDayCycleDocument Day() => WorldDayCycleDocument.FromFrames(Sky(0.2f), Water(2f), "Test day");

        [Fact]
        public void AddKeepsTheSlopSpacingAndTwentyPerTrack()
        {
            var day = Day();
            Assert.False(day.CanAdd(1, 0.02f));            // within the slop of the keyframe at 0
            Assert.True(day.Add(1, 0.5013f, Sky(0.8f)));   // snaps to the 0.005 increment
            Assert.Equal([0f, 0.5f], day.Track(1).Select(keyframe => keyframe.Position));
            Assert.False(day.Add(1, 0.52f, Sky(0.1f)));    // closer than the overlap threshold
            Assert.Equal(0.5f, day.Near(1, 0.51f)?.Position);
            Assert.Equal(0f, day.Near(1, 0.99f)?.Position); // wraps around midnight

            var empty = Day();
            for (var index = 1; index < WorldDayCycleDocument.MaxKeyframes; index++)
            {
                Assert.True(empty.Add(2, index * 0.04f, Sky(0.5f)), index.ToString());
            }

            Assert.Equal(19, empty.Track(2).Count);
            Assert.True(empty.Add(2, 0.9f, Sky(0.5f)));
            Assert.False(empty.CanAdd(2, 0.95f));
        }

        [Fact]
        public void RemoveClearAndCloneFollowTheTrackRules()
        {
            var day = Day();
            Assert.False(day.CanRemove(0));                // water keeps one keyframe
            Assert.False(day.Remove(1, 0f));               // so does the ground
            Assert.False(day.CanRemove(3));                // empty altitude track

            day.Add(1, 0.25f, Sky(0.5f));
            day.Add(1, 0.75f, Sky(0.9f));
            Assert.True(day.CloneTrack(1, 3));
            Assert.Equal(3, day.Track(3).Count);
            Assert.False(day.CloneTrack(0, 3));            // water never clones into a sky

            day.ClearTrack(1);
            Assert.Equal([0f], day.Track(1).Select(keyframe => keyframe.Position));
            day.ClearTrack(3);
            Assert.Empty(day.Track(3));
        }

        [Fact]
        public void MoveAndShiftCopyRefuseCollisions()
        {
            var day = Day();
            day.Add(1, 0.5f, Sky(0.8f));
            Assert.False(day.Move(1, 0.5f, 0.01f));        // lands on the keyframe at 0
            Assert.True(day.Move(1, 0.5f, 0.6f));
            Assert.Equal([0f, 0.6f], day.Track(1).Select(keyframe => keyframe.Position));
            Assert.True(day.Move(1, 0.6f, 0.3f, copy: true));
            Assert.Equal([0f, 0.3f, 0.6f], day.Track(1).Select(keyframe => keyframe.Position));
            Assert.Same(day.Track(1)[1].Frame, day.Track(1)[2].Frame);
        }

        [Fact]
        public void BlendLoopsAndEmptyAltitudeTracksFallBackToTheGround()
        {
            var day = Day();
            day.Add(1, 0.5f, Sky(0.8f));
            var middle = Assert.IsType<LlsdXml.Map>(day.Blend(1, 0.25f));
            Assert.Equal(0.5f, WorldSettingsEditorFields.Get(SettingsEditorKind.Sky, middle, "cloud_shadow"), 3);
            var wrapped = Assert.IsType<LlsdXml.Map>(day.Blend(1, 0.75f));
            Assert.Equal(0.5f, WorldSettingsEditorFields.Get(SettingsEditorKind.Sky, wrapped, "cloud_shadow"), 3);
            Assert.Same(day.Track(1)[1].Frame, day.Blend(1, 0.5f));
            Assert.Equal(0.5f, WorldSettingsEditorFields.Get(SettingsEditorKind.Sky, day.Blend(4, 0.25f)!, "cloud_shadow"), 3);
        }

        [Fact]
        public void DocumentRoundTripsThroughTheEnvironmentReader()
        {
            var day = Day();
            day.Add(1, 0.5f, Sky(0.8f));
            day.Move(1, 0.5f, 0.75f, copy: true);
            day.Add(0, 0.5f, Water(6f));
            var document = day.ToDocument();

            Assert.Equal("daycycle", SettingsCodec.ReadType(document));
            Assert.Equal("Test day", SettingsCodec.ReadName(document));
            var frames = Assert.IsType<LlsdXml.Map>(document.Entries["frames"]);
            Assert.Equal(4, frames.Entries.Count);         // the copied keyframe shares its frame

            var settings = Assert.IsType<EnvironmentSettings>(EnvironmentSettings.ReadDayCycle(document, 14400, 0));
            var reread = Assert.IsType<WorldDayCycleDocument>(WorldDayCycleDocument.FromEnvironment(settings, "again"));
            Assert.Equal([0f, 0.5f], reread.Track(0).Select(keyframe => keyframe.Position));
            Assert.Equal([0f, 0.5f, 0.75f], reread.Track(1).Select(keyframe => keyframe.Position));
            Assert.Equal(6f, WorldSettingsEditorFields.Get(SettingsEditorKind.Water, reread.Track(0)[1].Frame, "water_fog_density"), 3);
        }
    }
}
