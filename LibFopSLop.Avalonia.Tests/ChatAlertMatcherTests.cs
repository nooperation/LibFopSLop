using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ChatAlertMatcherTests
    {
        [Fact]
        public void MatchesInsideWordsWithoutCase()
        {
            var matcher = new ChatAlertMatcher([" cat ", "", "CAT", "sale now"]);
            Assert.Equal(["cat", "sale now"], matcher.Texts);
            Assert.Equal([(3, 6), (12, 15)], matcher.Find("conCATenate cat"));
            Assert.Equal([(0, 8)], matcher.Find("Sale Now!"));
            Assert.Empty(matcher.Find("dog"));
        }

        [Fact]
        public void OverlappingMatchesAreJoined()
        {
            Assert.Equal([(0, 5)], new ChatAlertMatcher(["aba"]).Find("ababa"));
            Assert.Equal([(1, 5)], new ChatAlertMatcher(["bc", "cde"]).Find("abcde"));
        }

        [Fact]
        public void LinksAreSearchedByWhatTheyShow()
        {
            const string body = "look [https://hidden.example/x my shop] here";
            var links = SlUrlMatcher.FindAll(body);
            Assert.Equal("shop", new ChatAlertMatcher(["shop"]).FindInMessage(body, links, null));
            Assert.Equal("here", new ChatAlertMatcher(["here"]).FindInMessage(body, links, null));
            Assert.Null(new ChatAlertMatcher(["hidden"]).FindInMessage(body, links, null));
            Assert.Null(ChatAlertMatcher.Empty.FindInMessage(body, links, null));
        }
    }
}
