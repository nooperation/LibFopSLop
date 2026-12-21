using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldVoiceVisualizerTests
    {
        [Fact]
        public void OfficialTexturesDecode()
        {
            Assert.NotNull(WorldVoiceVisualizerState.DotAsset);
            Assert.NotNull(WorldVoiceVisualizerState.RingsAsset);
        }

        [Fact]
        public void QuietParticipantShowsOnlyTheGreyDot()
        {
            var state = new WorldVoiceVisualizerState();
            state.Step(1.0, speaking: false, amplitude: 0f);
            state.Step(1.1, speaking: false, amplitude: 0f);
            Assert.False(state.Animating);
            Assert.Equal(0, state.ColorBucket);
            for (var wave = 1; wave < WorldVoiceVisualizerState.WaveCount; wave++)
            {
                Assert.False(state.TryGetWave(wave, out _, out _));
            }
        }

        [Fact]
        public void LouderSpeechTriggersMoreWavesAndTurnsGreenThenRed()
        {
            // render(): level = 1 + (int)(fraction * 5) with fraction = (amplitude - 0.2) / 0.5; waves 0..level light up.
            var soft = new WorldVoiceVisualizerState();
            soft.Step(1.0, true, 0.25f);
            Assert.Equal(1, CountWaves(soft));
            Assert.InRange(soft.ColorBucket, 1, 8);

            var loud = new WorldVoiceVisualizerState();
            loud.Step(1.0, true, 0.69f);
            Assert.Equal(5, CountWaves(loud));

            var overdriven = new WorldVoiceVisualizerState();
            overdriven.Step(1.0, true, 0.9f);
            Assert.Equal(6, CountWaves(overdriven));
            Assert.Equal(9, overdriven.ColorBucket);
            Assert.Equal(new System.Numerics.Vector3(1f, 0.2f, 0.2f), WorldVoiceVisualizerState.BucketColor(9));
        }

        [Fact]
        public void WavesFadeOverFourTenthsOfASecondAfterSpeechStops()
        {
            var state = new WorldVoiceVisualizerState();
            state.Step(1.0, true, 0.5f);
            state.Step(1.2, false, 0f);
            Assert.True(state.TryGetWave(1, out var half, out var opacity));
            Assert.InRange(opacity, 0.45f, 0.55f);
            Assert.Equal(WorldVoiceVisualizerState.WaveWidthScale, half.X, 3);
            state.Step(1.45, false, 0f);
            Assert.False(state.Animating);
            Assert.False(state.TryGetWave(1, out _, out _));
        }

        [Fact]
        public void IndicatorsReplaceDropsParticipantsThatLeft()
        {
            var indicators = new WorldVoiceIndicators();
            var a = Guid.NewGuid();
            var b = Guid.NewGuid();
            indicators.Replace(new Dictionary<Guid, WorldVoiceIndicator> { [a] = new(true, 0.5f), [b] = new(false, 0f) });
            indicators.Replace(new Dictionary<Guid, WorldVoiceIndicator> { [b] = new(true, 0.3f) });
            var copy = new Dictionary<Guid, WorldVoiceIndicator>();
            indicators.CopyTo(copy);
            Assert.Single(copy);
            Assert.True(copy[b].Speaking);
        }

        [Fact]
        public void LipSyncFollowsTheOfficialDigitStrings()
        {
            // Silence: both power transfers start with '0'.
            Assert.Equal((0f, 0f), WorldLipSync.Weights(1.0, 0f));
            // Amplitude 0.5: Ooh transfer index 8 ('6' = 0.66), Aah index 6 ('3' = 0.33); frame 0 is '1' and '2'.
            var (ooh, aah) = WorldLipSync.Weights(0.0, 0.5f);
            Assert.Equal(0.66f * 0.11f, ooh, 4);
            Assert.Equal(0.33f * 0.22f, aah, 4);
            // 0.25 s at 24 frames a second is frame 6: Ooh '8', Aah '7'.
            (ooh, aah) = WorldLipSync.Weights(0.25, 0.5f);
            Assert.Equal(0.66f * 0.88f, ooh, 4);
            Assert.Equal(0.33f * 0.77f, aah, 4);
            // Loud speech clamps to the last transfer entries ('9' = 0.99).
            (ooh, _) = WorldLipSync.Weights(0.25, 5f);
            Assert.Equal(0.99f * 0.88f, ooh, 4);
        }

        [Theory]
        [InlineData(0.1f, -1)]
        [InlineData(0.25f, 0)]
        [InlineData(0.45f, 1)]
        [InlineData(0.65f, 2)]
        public void GesticulationLevelsSplitTheAmplitudeRange(float amplitude, int expected)
        {
            Assert.Equal(expected, WorldLipSync.GesticulationLevel(amplitude));
        }

        private static int CountWaves(WorldVoiceVisualizerState state)
        {
            var count = 0;
            for (var wave = 1; wave < WorldVoiceVisualizerState.WaveCount; wave++)
            {
                if (state.TryGetWave(wave, out _, out _))
                {
                    count++;
                }
            }

            return count;
        }
    }
}
