using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AutoQualityTests
{
    [Theory]
    [InlineData(null, 1)]
    [InlineData("", 1)]
    [InlineData("ANGLE (Intel, Intel(R) UHD Graphics 620 Direct3D11 vs_5_0 ps_5_0, D3D11)", 0)]
    [InlineData("ANGLE (Intel, Intel(R) HD Graphics 4000 Direct3D11 vs_5_0 ps_5_0, D3D11)", 0)]
    [InlineData("ANGLE (Intel, Intel(R) Iris(R) Xe Graphics Direct3D11 vs_5_0 ps_5_0, D3D11)", 1)]
    [InlineData("ANGLE (NVIDIA, NVIDIA GeForce RTX 3070 Direct3D11 vs_5_0 ps_5_0, D3D11)", 2)]
    [InlineData("AMD Radeon RX 6800", 2)]
    [InlineData("ANGLE (Microsoft, Microsoft Basic Render Driver Direct3D11 vs_5_0 ps_5_0, D3D11)", 0)]
    [InlineData("llvmpipe (LLVM 15.0.7, 256 bits)", 0)]
    [InlineData("Apple M3", 1)]
    public void PicksTierFromRendererName(string? rendererName, int expected)
    {
        Assert.Equal(expected, WorldViewport.SelectAutoQuality(rendererName));
    }
}
