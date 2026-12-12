using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;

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

    [Theory]
    [InlineData("ANGLE (NVIDIA, NVIDIA GeForce RTX 3070 Direct3D11 vs_5_0 ps_5_0, D3D11)", 8L * 1024 * 1024 * 1024)]
    [InlineData("AMD Radeon RX 6800", 4L * 1024 * 1024 * 1024)]
    [InlineData("ANGLE (Intel, Intel(R) Iris(R) Xe Graphics Direct3D11 vs_5_0 ps_5_0, D3D11)", 4L * 1024 * 1024 * 1024)]
    public void EnoughVramKeepsTheNameBasedTier(string rendererName, long budgetBytes)
    {
        Assert.Equal(WorldViewport.SelectAutoQuality(rendererName), WorldViewport.SelectAutoQuality(rendererName, budgetBytes));
    }

    [Theory]
    [InlineData("ANGLE (NVIDIA, NVIDIA GeForce RTX 3070 Direct3D11 vs_5_0 ps_5_0, D3D11)")]
    [InlineData("AMD Radeon RX 6800")]
    public void SubTwoGigabyteDiscretePartsDropToBalanced(string rendererName)
    {
        // The official VRAMLT2GB feature mask; llfeaturemanager.cpp:865-868.
        Assert.Equal(1, WorldViewport.SelectAutoQuality(rendererName, 1536L * 1024 * 1024));
    }

    [Fact]
    public void IntelSharedBudgetCapsAtTwentyFivePercentOfPhysicalMemory()
    {
        var gigabytes = 1024L * 1024 * 1024;
        var budget = GraphicsMemoryQuery.EstimateBudgetBytes(
            vendorId: 0x8086,
            adapterName: "Intel(R) Iris(R) Xe Graphics",
            dedicatedVideoMemoryBytes: 128L * 1024 * 1024,
            sharedSystemMemoryBytes: 8 * gigabytes,
            physicalMemoryBytes: 16 * gigabytes);

        Assert.Equal(4 * gigabytes, budget);
    }

    [Fact]
    public void IntelSharedBudgetFallsBackToTwoGigabytesWithoutPhysicalMemory()
    {
        var budget = GraphicsMemoryQuery.EstimateBudgetBytes(
            vendorId: 0x8086,
            adapterName: "Intel(R) UHD Graphics 620",
            dedicatedVideoMemoryBytes: 128L * 1024 * 1024,
            sharedSystemMemoryBytes: 8L * 1024 * 1024 * 1024,
            physicalMemoryBytes: 0);

        Assert.Equal(2L * 1024 * 1024 * 1024, budget);
    }

    [Fact]
    public void DiscreteBudgetUsesDedicatedMemory()
    {
        const long dedicated = 8L * 1024 * 1024 * 1024;
        var budget = GraphicsMemoryQuery.EstimateBudgetBytes(
            vendorId: 0x10DE,
            adapterName: "NVIDIA GeForce RTX 3070",
            dedicatedVideoMemoryBytes: dedicated,
            sharedSystemMemoryBytes: 16L * 1024 * 1024 * 1024,
            physicalMemoryBytes: 32L * 1024 * 1024 * 1024);

        Assert.Equal(dedicated, budget);
    }
}
