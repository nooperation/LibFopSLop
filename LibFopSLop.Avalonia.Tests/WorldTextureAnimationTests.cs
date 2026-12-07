using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldTextureAnimationTests
    {
        [Fact]
        public void LoopingAnimationScrollsTilesAndWraps()
        {
            var animation = new WorldTextureAnimation(
                WorldTextureAnimation.On | WorldTextureAnimation.Loop,
                Face: -1,
                SizeX: 4,
                SizeY: 4,
                Start: 0,
                Length: 0,
                Rate: 1);
            var material = new WorldSurfaceMaterial
            {
                TextureAnimation = animation,
                UsesCenteredTextureTransform = true,
            };

            Assert.Equal(0f, animation.ComputeFrame(0), 3);
            Assert.Equal(5f, animation.ComputeFrame(5), 3);
            Assert.Equal(0f, animation.ComputeFrame(16), 3);

            var frameFive = material.GetShaderTextureTransform(5);
            // The center-pivot conversion of a 4x4 tile at frame 5 (tile 1,1).
            Assert.True(Vector2.Distance(new Vector2(0.25f, 0.5f), frameFive.Offset) < 0.001f);

            var translated = animation.Animate(WorldTextureTransform.Identity, 5);
            Assert.Equal(new Vector2(0.25f, 0.25f), translated.Scale);
            Assert.True(Vector2.Distance(new Vector2(-0.125f, 0.125f), translated.Offset) < 0.001f);
        }

        [Fact]
        public void RotateModeReplacesTheTextureRotation()
        {
            var animation = new WorldTextureAnimation(
                WorldTextureAnimation.On | WorldTextureAnimation.Rotate,
                Face: 2,
                SizeX: 4,
                SizeY: 4,
                Start: 0,
                Length: 0,
                Rate: 2);

            Assert.Equal(0f, animation.ComputeFrame(0.4f), 3);
            Assert.Equal(1f, animation.ComputeFrame(0.6f), 3);
            Assert.Equal(1f, animation.Animate(WorldTextureTransform.Identity, 0.6f).Rotation, 3);
            Assert.True(animation.AppliesTo(2));
            Assert.False(animation.AppliesTo(1));
        }

        [Fact]
        public void SmoothModeKeepsFractionalFrames()
        {
            var animation = new WorldTextureAnimation(
                WorldTextureAnimation.On | WorldTextureAnimation.Smooth,
                Face: -1,
                SizeX: 4,
                SizeY: 4,
                Start: 0,
                Length: 16,
                Rate: 1);

            Assert.Equal(0.5f, animation.ComputeFrame(0.5f), 3);
            Assert.True(animation.AppliesTo(0));
        }

        [Fact]
        public void GltfTransformsIgnorePrimTextureAnimation()
        {
            var animation = new WorldTextureAnimation(
                WorldTextureAnimation.On | WorldTextureAnimation.Loop,
                Face: -1,
                SizeX: 4,
                SizeY: 4,
                Start: 0,
                Length: 0,
                Rate: 1);
            var material = new WorldSurfaceMaterial
            {
                TextureAnimation = animation,
                UsesCenteredTextureTransform = false,
                TextureOffset = new Vector2(0.25f, 0.5f),
            };

            var transform = material.GetShaderTextureTransform(5);
            Assert.Equal(material.TextureOffset, transform.Offset);
        }
    }
}
