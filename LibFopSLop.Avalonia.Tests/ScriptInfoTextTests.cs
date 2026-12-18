using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ScriptInfoTextTests
    {
        [Fact]
        public void MemoryAndUrlLinesUseTheOfficialStrings()
        {
            Assert.Equal("Memory used: 128 kb out of 1024 kb; 896 kb available", MainViewModel.ScriptInfoMemoryText(128 * 1024, 1024 * 1024));
            Assert.Equal("Memory used: 4736 kb", MainViewModel.ScriptInfoMemoryText(4736 * 1024, 0));
            Assert.Equal(string.Empty, MainViewModel.ScriptInfoMemoryText(null, 10));
            Assert.Equal("URLs used: 2 out of 38; 36 available", MainViewModel.ScriptInfoUrlText(2, 38));
            Assert.Equal("URLs used: 2", MainViewModel.ScriptInfoUrlText(2, null));
        }

        [Fact]
        public void AttachmentLocationKeysMapToDisplayNames()
        {
            Assert.Equal("Right Hand", AttachmentLocationNames.Describe("ATTACH_RHAND"));
            Assert.Equal("HUD Center 2", AttachmentLocationNames.Describe("ATTACH_HUD_CENTER_2"));
            Assert.Equal("Somewhere", AttachmentLocationNames.Describe("Somewhere"));
        }
    }
}
