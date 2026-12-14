using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class PbrMaterialOverrideTests
    {
        [Theory]
        [InlineData(0, WorldAlphaMode.Opaque)]
        [InlineData(1, WorldAlphaMode.Blend)]
        [InlineData(2, WorldAlphaMode.Mask)]
        public void OverrideAlphaModeUsesTheGltfWireEnum(int wireValue, WorldAlphaMode expected)
        {
            var face = new ObjectMaterialFaceOverride(
                0,
                [],
                [1, 1, 1, 1],
                [0, 0, 0],
                null,
                null)
            {
                AlphaMode = wireValue,
            };

            var result = MainViewModel.ApplyPbrOverride(new WorldSurfaceMaterial(), face);

            Assert.Equal(expected, result.AlphaMode);
            Assert.False(result.AutoDetectAlpha);
        }

        [Fact]
        public void MissingOverrideAlphaModeKeepsTheBaseMaterial()
        {
            var material = new WorldSurfaceMaterial
            {
                AlphaMode = WorldAlphaMode.Blend,
                AutoDetectAlpha = true,
            };
            var face = new ObjectMaterialFaceOverride(
                0,
                [],
                [1, 1, 1, 1],
                [0, 0, 0],
                null,
                null);

            var result = MainViewModel.ApplyPbrOverride(material, face);

            Assert.Equal(WorldAlphaMode.Blend, result.AlphaMode);
            Assert.True(result.AutoDetectAlpha);
        }
    }
}
