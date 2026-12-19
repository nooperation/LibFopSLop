using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Protocol.Http;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class PrimMediaTests
    {
        [Fact]
        public void NewMediaUsesTheViewerEntryDefaults()
        {
            // LLMediaEntry::LLMediaEntry (llmediaentry.cpp:80-98): standard controls, nothing automatic, PERM_ALL.
            var entry = MainViewModel.NewMediaEntry("https://example.invalid/");
            Assert.True(entry.HasMedia);
            Assert.Equal("https://example.invalid/", entry.HomeUrl);
            Assert.Equal("https://example.invalid/", entry.CurrentUrl);
            Assert.Equal(0, entry.Controls);
            Assert.False(entry.AutoPlay || entry.AutoLoop || entry.AutoScale || entry.AutoZoom || entry.FirstClickInteract);
            Assert.Equal(7, entry.PermsInteract);
            Assert.Equal(7, entry.PermsControl);
            Assert.False(ObjectMediaEntry.None.HasMedia);
        }

        [Fact]
        public void FocusTextPrefersTheCurrentUrlThenHome()
        {
            var loading = new PrimMediaFocus(Guid.NewGuid(), 3, "Panel", null, "loading media…");
            Assert.False(loading.HasUrl);
            Assert.Equal("Panel, face 3: loading media…", loading.Text);

            var home = loading with { Entry = new ObjectMediaEntry { HomeUrl = "https://example.invalid/home" } };
            Assert.Equal("https://example.invalid/home", home.Url);

            var current = loading with { Entry = new ObjectMediaEntry { HomeUrl = "https://example.invalid/home", CurrentUrl = "https://example.invalid/now" } };
            Assert.Equal("Panel, face 3: https://example.invalid/now", current.Text);

            var empty = loading with { Entry = new ObjectMediaEntry() };
            Assert.Equal("Panel, face 3: media without a URL", empty.Text);
        }
    }
}
