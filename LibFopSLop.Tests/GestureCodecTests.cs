using System.Text;
using LibFopSLop.Protocol;

namespace LibFopSLop.Tests
{
    public sealed class GestureCodecTests
    {
        // A real asset read from the grid: "Official BOOP Gesture - By Long Pausch" (137 bytes, LLDataPackerAsciiBuffer).
        private const string BoopHex =
            "320A3235350A300A626F6F700A0A340A300A626F6F705F616E696D0A66393934333537652D346435632D346133372D643563362D6262343533343337316562640A300A310A626F6F70320A39626666353732652D633631622D353931622D356361342D3537303238303166393165630A300A330A302E3530303030300A310A320A424F4F500A300A00";

        [Fact]
        public void GestureCodecDecodesARealAsciiAsset()
        {
            var asset = Convert.FromHexString(BoopHex);
            var gesture = GestureCodec.Decode(asset);
            Assert.Equal((byte)255, gesture.Key);
            Assert.Equal("boop", gesture.Trigger);
            Assert.Equal(string.Empty, gesture.ReplaceText);
            Assert.Equal(4, gesture.Steps.Count);
            var animation = Assert.IsType<GestureAnimationStep>(gesture.Steps[0]);
            Assert.Equal("boop_anim", animation.AnimationName);
            var sound = Assert.IsType<GestureSoundStep>(gesture.Steps[1]);
            Assert.Equal("boop2", sound.SoundName);
            var wait = Assert.IsType<GestureWaitStep>(gesture.Steps[2]);
            Assert.Equal(0.5f, wait.WaitSeconds, 0.001f);
            Assert.Equal(1u, wait.Flags);
            Assert.Equal("BOOP", Assert.IsType<GestureChatStep>(gesture.Steps[3]).ChatText);
        }

        [Fact]
        public void GestureCodecRoundTripsTheAsciiPackerFormat()
        {
            var soundId = new Guid("aaaa1111-2222-3333-4444-555566667777");
            var gesture = new GestureFile(255, 3, "hello", "hi", [
                new GestureAnimationStep("wave", soundId),
                new GestureSoundStep("click", soundId, 1),
                new GestureChatStep("/hello there"),
                new GestureWaitStep(1.5f, 1),
            ]);
            var asset = GestureCodec.Encode(gesture);
            Assert.Equal((byte)'2', asset[0]);
            Assert.Equal((byte)0, asset[^1]);
            var decoded = GestureCodec.Decode(asset);
            Assert.Equal(gesture.Trigger, decoded.Trigger);
            Assert.Equal(gesture.ReplaceText, decoded.ReplaceText);
            Assert.Equal(gesture.Mask, decoded.Mask);
            Assert.Equal(gesture.Steps.Count, decoded.Steps.Count);
            Assert.Equal(soundId, Assert.IsType<GestureAnimationStep>(decoded.Steps[0]).AnimationAssetId);
            Assert.Equal(1u, Assert.IsType<GestureSoundStep>(decoded.Steps[1]).Flags);
            Assert.Equal("/hello there", Assert.IsType<GestureChatStep>(decoded.Steps[2]).ChatText);
            Assert.Equal(1.5f, Assert.IsType<GestureWaitStep>(decoded.Steps[3]).WaitSeconds, 0.001f);
            Assert.Equal(Encoding.UTF8.GetString(asset), Encoding.UTF8.GetString(GestureCodec.Encode(decoded)));
        }

        [Fact]
        public void GestureCodecDropsTheCarriageReturnOldViewersLeftInAnimationNames()
        {
            var gesture = GestureCodec.Decode("2\n255\n0\n/hey\nHey!\n1\n0\nWave\r\n9b29cd61-c45b-5689-ded2-91756b8d76a9\n0\n\0"u8.ToArray());
            Assert.Equal("Wave", Assert.IsType<GestureAnimationStep>(Assert.Single(gesture.Steps)).AnimationName);
        }

        [Fact]
        public void GestureCodecRejectsMalformedOrUnsupportedAssets()
        {
            Assert.Throws<ArgumentException>(() => GestureCodec.Encode(new GestureFile(255, 0, "bad\ntrigger", string.Empty, [])));
            Assert.Throws<FormatException>(() => GestureCodec.Decode(Convert.FromHexString(BoopHex)[..^8]));
            Assert.Throws<FormatException>(() => GestureCodec.Decode("1\n255\n0\nx\n\n0\n\0"u8.ToArray()));
            Assert.Throws<FormatException>(() => GestureCodec.Decode("<?llsd/binary?>\n{}\n"u8.ToArray()));
        }

        [Fact]
        public void GestureCodecEnforcesTheViewerSaveLimit()
        {
            var steps = Enumerable.Range(0, 20)
                .Select(index => (GestureStep)new GestureChatStep(new string((char)('a' + (index % 26)), 60)))
                .ToArray();
            Assert.True(GestureCodec.Encode(new GestureFile(255, 0, "small", string.Empty, [steps[0]])).Length < GestureCodec.MaximumSavedBytes);
            Assert.Throws<ArgumentException>(() => GestureCodec.Encode(new GestureFile(255, 0, "large", string.Empty, steps)));
        }
    }
}
