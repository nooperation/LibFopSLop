using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class MemoryMapsTests
{
    [Fact]
    public void EachMappingGetsItsOwnNumbers()
    {
        string[] lines =
        [
            "7a10000000-7a10200000 r-xp 00001000 fd:05 1234                           /data/app/lib/arm64/lib one.so",
            "Size:               2048 kB",
            "Pss:                 512 kB",
            "Private_Dirty:         4 kB",
            "VmFlags: rd ex mr mw me",
            "7a10200000-7a10300000 rw-p 00000000 00:00 0 ",
            "Size:               1024 kB",
            "Pss:                1000 kB",
            "Private_Dirty:      1000 kB",
        ];

        var mappings = MemoryMaps.Parse(lines);

        Assert.Equal(2, mappings.Count);
        Assert.Equal(new MemoryMaps.Mapping("/data/app/lib/arm64/lib one.so", "r-xp", 2048, 512, 4), mappings[0]);
        Assert.Equal(new MemoryMaps.Mapping("(no name)", "rw-p", 1024, 1000, 1000), mappings[1]);
    }
}
