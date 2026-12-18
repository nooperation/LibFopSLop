using LibFopSLop.Avalonia.Services;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class EmojiDictionaryTests
    {
        [Fact]
        public void LoadsOfficialDictionaryWithGroups()
        {
            var dictionary = EmojiDictionary.Instance;
            Assert.True(dictionary.Emojis.Count > 1300);
            Assert.Equal("all", dictionary.Groups[0].Name);
            Assert.Equal(dictionary.Categories.Count, dictionary.Groups[0].Categories.Length);
            Assert.Equal("others", dictionary.Groups[^1].Name);
            Assert.DoesNotContain(dictionary.Categories, category => category == "components");
            Assert.True(dictionary.TryGetByShortCode(":grinning_face:", out var grin));
            Assert.Equal("\U0001F600", grin.Character);
        }

        [Theory]
        [InlineData(":smiling_face:", ":smi", true)]
        [InlineData(":smiling_face:", ":face", true)]
        [InlineData(":smiling_face:", ":smilingface", true)]
        [InlineData(":smiling_face:", ":SMI", true)]
        [InlineData(":smiling_face:", ":fx", false)]
        [InlineData(":thumbs_up:", ":thumbsup", true)]
        [InlineData(":cat:", ":", false)]
        public void SearchInShortCodeMatchesOfficial(string shortCode, string needle, bool expected)
        {
            Assert.Equal(expected, EmojiDictionary.SearchInShortCode(shortCode, needle, out _, out _));
        }

        [Fact]
        public void SearchFirstOccurrenceOnly()
        {
            // The official search anchors on the first occurrence of the needle's first letter and does not retry.
            Assert.False(EmojiDictionary.SearchInShortCode(":aab:", ":ab", out _, out _));
        }

        [Fact]
        public void UsageOrdersRecentAndFrequent()
        {
            var state = new EmojiUsageState();
            state.Use(1);
            state.Use(2);
            state.Use(2);
            state.Use(3);
            Assert.Equal([3, 2, 1], state.Recent);
            Assert.Equal(2, state.Frequent[0].CodePoint);
            Assert.Equal(2, state.Frequent[0].Count);
            Assert.Equal(3, state.Frequent[1].CodePoint);

            var copy = EmojiUsageState.Parse(state.Serialize());
            Assert.Equal(state.Recent, copy.Recent);
            Assert.Equal(2, copy.Frequent[0].CodePoint);
            Assert.Equal(1, copy.Frequent[^1].Count);
        }

        [Fact]
        public void ParseRebasesCounts()
        {
            var state = EmojiUsageState.Parse("10,11\n10:9,11:4\n");
            Assert.Equal(6, state.Frequent[0].Count);
            Assert.Equal(1, state.Frequent[1].Count);
        }

        [Fact]
        public void ExpandsDictionaryShortcodesInOnePass()
        {
            Assert.Equal("\U0001F427", EmojiShortcodes.Replace(":penguin:"));
            Assert.Equal("10:30 \U0001F427", EmojiShortcodes.Replace("10:30 :penguin:"));
            Assert.Equal(":not_an_emoji_name:", EmojiShortcodes.Replace(":not_an_emoji_name:"));
            Assert.Equal("a \U0001F60A b", EmojiShortcodes.Replace("a :) b"));
            var plain = "no emoji here";
            Assert.Same(plain, EmojiShortcodes.Replace(plain));
        }

        [Theory]
        [InlineData("hi :sm", 6, 3)]
        [InlineData(":sm", 3, 0)]
        [InlineData("hi :smile:", 10, 3)]
        [InlineData("a :thumbs-up", 12, 2)]
        [InlineData("hi :s", 5, -1)]
        [InlineData("hi :", 4, -1)]
        [InlineData("at 12:30", 8, -1)]
        [InlineData("no colon", 8, -1)]
        [InlineData("hi :sm more", 11, -1)]
        public void DetectsTheShortcodeBeforeTheCaret(string text, int caret, int expectedStart)
        {
            var found = EmojiDictionary.IsCursorInEmojiCode(text, caret, out var start);
            Assert.Equal(expectedStart >= 0, found);
            Assert.Equal(expectedStart, start);
        }

        [Fact]
        public void FindByShortCodeGroupsByMatchPosition()
        {
            var results = new List<EmojiCompletion>();
            EmojiDictionary.Instance.FindByShortCode(":fac", results, renderableOnly: false);
            Assert.NotEmpty(results);
            Assert.StartsWith(":fac", results[0].Emoji.Name);
            Assert.Equal(1, results[0].Begin);
            for (var i = 1; i < results.Count; i++)
            {
                Assert.True(results[i - 1].Begin < results[i].Begin
                    || (results[i - 1].Begin == results[i].Begin && results[i - 1].Emoji.Index < results[i].Emoji.Index));
            }

            Assert.Contains(results, match => match.Begin > 1);
            EmojiDictionary.Instance.FindByShortCode("fac", results, renderableOnly: false);
            Assert.Empty(results);
        }
    }
}
