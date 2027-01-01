using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class SettingsEditorFieldsTests
    {
        private static readonly LlsdXml.Map Empty = new(new Dictionary<string, LlsdXml.Value>());

        [Theory]
        [InlineData("1.25", 1.25)]
        [InlineData(" 99999 ", 0)]
        [InlineData("-99999", 0)]
        public void TypedNumbersMoveTheSliderInsideItsRange(string text, double expected)
        {
            var changes = new List<float>();
            var set = new EnvironmentFieldSet(SettingsEditorKind.Sky, (_, value) => changes.Add(value), static (_, _) => { }, static _ => true);
            var row = set.Tabs.SelectMany(static tab => tab.Fields).First(static field => field.Minimum <= 1.25 && field.Maximum >= 2);

            Assert.True(row.TrySetText(text));

            var wanted = expected != 0 ? expected : text.Contains('-') ? row.Minimum : row.Maximum;
            Assert.Equal(wanted, row.Value, 5);
            Assert.True(changes.Count <= 1);
        }

        [Fact]
        public void AnUnchangedOrUnreadableNumberKeepsEveryDigitOfTheValue()
        {
            var changes = new List<float>();
            var set = new EnvironmentFieldSet(SettingsEditorKind.Sky, (_, value) => changes.Add(value), static (_, _) => { }, static _ => true);
            var row = set.Tabs.SelectMany(static tab => tab.Fields).First(static field => field.Minimum <= 1.25 && field.Maximum >= 2);
            row.Load(1.23456f);

            Assert.True(row.TrySetText(row.ValueText));
            Assert.False(row.TrySetText("much"));
            Assert.False(row.TrySetText("NaN"));
            Assert.False(row.TrySetText(string.Empty));

            Assert.Equal(1.23456, row.Value, 4);
            Assert.Empty(changes);
        }

        [Fact]
        public void EveryFieldReadsItsDefaultFromAnEmptyFrameInsideItsRange()
        {
            foreach (var kind in new[] { SettingsEditorKind.Sky, SettingsEditorKind.Water })
            {
                foreach (var field in WorldSettingsEditorFields.Fields(kind))
                {
                    var value = WorldSettingsEditorFields.Get(kind, Empty, field.Id);
                    Assert.True(float.IsFinite(value), field.Id);
                    var written = WorldSettingsEditorFields.Set(kind, Empty, field.Id, Math.Clamp(value, field.Minimum, field.Maximum) * 0.5f + field.Maximum * 0.25f);
                    var expected = Math.Clamp(value, field.Minimum, field.Maximum) * 0.5f + field.Maximum * 0.25f;
                    Assert.True(MathF.Abs(WorldSettingsEditorFields.Get(kind, written, field.Id) - expected) < 0.02f * MathF.Max(1f, MathF.Abs(expected)), field.Id);
                }
            }
        }

        [Fact]
        public void TheThreePartsOfAColourMakeOneSwatch()
        {
            var changes = new List<(string Id, float Value)>();
            var set = new EnvironmentFieldSet(SettingsEditorKind.Sky, (id, value) => changes.Add((id, value)), (_, _) => { }, _ => true);
            set.Load(Empty);
            var tab = set.Tabs[0];

            Assert.Equal(["Ambient", "Blue horizon", "Blue density"], tab.Colors.Select(color => color.Label));
            Assert.DoesNotContain(tab.Fields, field => field.Label.Contains("Ambient", StringComparison.Ordinal));
            Assert.Equal(["Sun and moon"], set.Tabs.Single(entry => entry.Header == WorldSettingsEditorFields.SunMoonTab).Colors.Select(color => color.Label));
            Assert.Empty(changes);

            tab.Colors[1].SetColor(new(1f, 0.5f, 0f));

            Assert.Equal([("blue_horizon.0", 1f), ("blue_horizon.1", 0.5f), ("blue_horizon.2", 0f)], changes);
            Assert.Equal("#FF8000", tab.Colors[1].Hex);
        }

        [Fact]
        public void SkyScalesAndPlacementFollowTheOfficialSetters()
        {
            // density_multiplier lives in legacy_haze and shows /0.001 (SLIDER_SCALE_DENSITY_MULTIPLIER).
            var frame = WorldSettingsEditorFields.Set(SettingsEditorKind.Sky, Empty, "density_multiplier", 0.5f);
            var haze = Assert.IsType<LlsdXml.Map>(frame.Entries["legacy_haze"]);
            Assert.Equal(0.0005, Assert.IsType<LlsdXml.Scalar<double>>(haze.Entries["density_multiplier"]).Data, 6);
            Assert.False(frame.Entries.ContainsKey("density_multiplier"));

            // Two-component scroll keeps the other component.
            frame = WorldSettingsEditorFields.Set(SettingsEditorKind.Sky, Empty, "cloud_scroll_rate.1", 5f);
            Assert.Equal([0.2f, 5f], WorldPersonalSky.ReadValues(frame, "cloud_scroll_rate")!);
            frame = WorldSettingsEditorFields.Set(SettingsEditorKind.Sky, frame, "cloud_scroll_rate.0", -3f);
            Assert.Equal([-3f, 5f], WorldPersonalSky.ReadValues(frame, "cloud_scroll_rate")!);
        }

        [Fact]
        public void WaveDirectionsShowFlippedLikeThePanel()
        {
            Assert.Equal(-1.05f, WorldSettingsEditorFields.Get(SettingsEditorKind.Water, Empty, "wave1_direction.0"), 4);
            var frame = WorldSettingsEditorFields.Set(SettingsEditorKind.Water, Empty, "wave1_direction.1", 2f);
            Assert.Equal([1.05f, -2f], WorldPersonalSky.ReadValues(frame, "wave1_direction")!);
        }

        [Fact]
        public void ATextureWhoseIdIsHiddenStaysUntilAnotherOneIsSet()
        {
            var changes = new List<Guid>();
            var cloud = Guid.NewGuid();
            var set = new EnvironmentFieldSet(SettingsEditorKind.Sky, (_, _) => { }, (_, id) => changes.Add(id), id => id != cloud);
            set.Load(WorldSettingsEditorFields.SetTexture(Empty, "cloud_id", cloud));
            var row = set.Tabs.SelectMany(static tab => tab.Textures).Single(static texture => texture.Texture.Key == "cloud_id");
            Assert.Equal(string.Empty, row.Text);
            Assert.Equal(ShownAssetId.HiddenText, row.Hint);

            row.CommitCommand.Execute(null);
            Assert.Equal(cloud, row.Id);

            row.RemoveCommand.Execute(null);
            Assert.Equal("None", row.Hint);
            Assert.False(row.HasError);

            var typed = Guid.NewGuid();
            row.Text = typed.ToString();
            row.CommitCommand.Execute(null);
            Assert.Equal(typed.ToString(), row.Text);
            Assert.Equal([cloud, Guid.Empty, typed], changes);

            row.Text = string.Empty;
            Assert.Equal("None", row.Hint);
            row.Text = "cloud";
            row.CommitCommand.Execute(null);
            Assert.True(row.HasError);
            Assert.Equal(typed, row.Id);
        }

        [Fact]
        public void TexturesAndSavedDocumentCarryTypeAndName()
        {
            var cloud = Guid.NewGuid();
            var frame = WorldSettingsEditorFields.SetTexture(Empty, "cloud_id", cloud);
            Assert.Equal(cloud, WorldSettingsEditorFields.GetTexture(frame, "cloud_id"));
            Assert.Equal(Guid.Empty, WorldSettingsEditorFields.GetTexture(frame, "sun_id"));

            var document = WorldSettingsEditorFields.Document(SettingsEditorKind.Water, frame, "My Water");
            Assert.Equal("water", SettingsCodec.ReadType(document));
            Assert.Equal("My Water", SettingsCodec.ReadName(document));
        }

        [Fact]
        public void CaptureWaterBlendsTheWaterKeyframesAroundTheDayPosition()
        {
            static LlsdXml.Map Water(float density) => WorldSettingsEditorFields.Set(SettingsEditorKind.Water, Empty, "water_fog_density", density);
            var settings = new EnvironmentSettings
            {
                DayLength = 14400,
                Tracks =
                [
                    new EnvironmentTrack([new EnvironmentKeyframe(0, "w0", "water", null), new EnvironmentKeyframe(0.5, "w1", "water", null)]),
                    new EnvironmentTrack([new EnvironmentKeyframe(0, "s0", "sky", null)]),
                ],
                Frames = new Dictionary<string, LlsdXml.Value> { ["w0"] = Water(2f), ["w1"] = Water(6f), ["s0"] = Empty },
            };

            var captured = Assert.IsType<LlsdXml.Map>(WorldSettingsEditorFields.CaptureWater(settings, DateTimeOffset.UnixEpoch, forcedPosition: 0.25));
            Assert.Equal(4f, WorldSettingsEditorFields.Get(SettingsEditorKind.Water, captured, "water_fog_density"), 3);
            Assert.Null(WorldSettingsEditorFields.CaptureWater(new EnvironmentSettings(), DateTimeOffset.UnixEpoch, 0.25));
        }
    }
}
