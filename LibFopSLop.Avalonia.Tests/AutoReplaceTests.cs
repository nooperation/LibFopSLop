using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class AutoReplaceTests
    {
        [Fact]
        public void DefaultsAreTheOfficialLists()
        {
            var settings = AutoReplaceSettings.LoadDefaults();
            Assert.Equal(new[] { "Abbreviations", "Spelling Corrections" }, settings.Lists.Select(list => list.Name));
            Assert.Equal("be right back", settings.ReplacementFor("brb"));
            Assert.True(settings.Lists[1].Replacements.Count > 1000);
        }

        [Fact]
        public void ReplacesOnlyTheWordBeforeATypedSpace()
        {
            var settings = AutoReplaceSettings.LoadDefaults();
            Assert.True(settings.TryReplaceBeforeCaret("ok brb ", 7, out var start, out var length, out var replacement));
            Assert.Equal((3, 3, "be right back"), (start, length, replacement));
            // No space before the caret, a space after a space, or a word inside a longer word: nothing.
            Assert.False(settings.TryReplaceBeforeCaret("ok brb", 6, out _, out _, out _));
            Assert.False(settings.TryReplaceBeforeCaret("ok brb  ", 8, out _, out _, out _));
            Assert.False(settings.TryReplaceBeforeCaret("xbrb ", 5, out _, out _, out _));
            // Keywords are case-sensitive like the LLSD map lookup.
            Assert.False(settings.TryReplaceBeforeCaret("BRB ", 4, out _, out _, out _));
            // The caret can be mid-text.
            Assert.True(settings.TryReplaceBeforeCaret("brb tail", 4, out start, out length, out _));
            Assert.Equal((0, 3), (start, length));
        }

        [Fact]
        public void FirstListWinsAndUnderscoresArePartOfWords()
        {
            var settings = new AutoReplaceSettings(
            [
                new AutoReplaceList("High", new Dictionary<string, string> { ["my_word"] = "first" }),
                new AutoReplaceList("Low", new Dictionary<string, string> { ["my_word"] = "second" }),
            ]);
            Assert.True(settings.TryReplaceBeforeCaret("a my_word ", 10, out var start, out _, out var replacement));
            Assert.Equal((2, "first"), (start, replacement));
        }

        [Fact]
        public void SaveLoadAndExportRoundTrip()
        {
            var directory = Path.Combine(Path.GetTempPath(), "fopslop-autoreplace-" + Guid.NewGuid().ToString("N"));
            try
            {
                var path = Path.Combine(directory, AutoReplaceSettings.FileName);
                var settings = new AutoReplaceSettings([new AutoReplaceList("Mine", new Dictionary<string, string> { ["ty"] = "thank you & <3" })]);
                settings.Save(path);
                var loaded = AutoReplaceSettings.Load(path);
                Assert.Equal("thank you & <3", loaded.ReplacementFor("ty"));

                using var stream = new MemoryStream();
                AutoReplaceSettings.ExportList(loaded.Lists[0], stream);
                stream.Position = 0;
                var imported = AutoReplaceSettings.ParseList(stream);
                Assert.Equal("Mine", imported!.Name);
                Assert.Equal("thank you & <3", imported.Replacements["ty"]);
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        }

        [Fact]
        public void MissingFileFallsBackToDefaults()
        {
            var settings = AutoReplaceSettings.Load(Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N"), "autoreplace.xml"));
            Assert.Equal("by the way", settings.ReplacementFor("btw"));
        }
    }
}
