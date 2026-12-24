using LibFopSLop.Client;

namespace LibFopSLop.Tests
{
    public sealed class LinkSafetyTests
    {
        [Theory]
        [InlineData("https://secondlife.com/", true)]
        [InlineData("https://marketplace.secondlife.com/p/1", true)]
        [InlineData("http://maps.secondlife.com/secondlife/Ahern/1/2/3", true)]
        [InlineData("https://SECONDLIFE.COM./x", true)]
        [InlineData("https://status.secondlifegrid.net", true)]
        [InlineData("https://secondlife.com.evil.ru/", false)]
        [InlineData("https://notsecondlife.com/", false)]
        [InlineData("https://secondlife.com@evil.ru/", false)]
        [InlineData("https://simhost-0e146837f0a4f3984.agni.secondlife.io:12043/cap/4780fa80-aa75-0fc0-05c3-f83c4fd02479", false)]
        [InlineData("http://sim10317.agni.lindenlab.com:12046/cap/x", false)]
        [InlineData("https://evil.ru/secondlife.com", false)]
        [InlineData("https://evil.ru/?u=https://secondlife.com", false)]
        [InlineData("secondlife:///app/agent/0e346d8b-4433-4d66-a6b0-fd37083abc4c/about", false)]
        public void OnlyRealLindenHostsAreOfficial(string url, bool official)
        {
            Assert.Equal(official, LinkSafety.Check(url).IsOfficial);
        }

        [Theory]
        [InlineData("[https://badsite.com google.com]", "google.com")]
        [InlineData("[https://badsite.com Go to www.google.com now]", "www.google.com")]
        [InlineData("[https://badsite.com marketplace.secondlife.com/p/12]", "marketplace.secondlife.com")]
        [InlineData("[https://google.com.badsite.com google.com]", "google.com")]
        [InlineData("[https://badsite.com google\u3002com]", "google.com")]
        [InlineData("[https://badsite.com goo\u200Bgle.com]", "google.com")]
        [InlineData("[https://badsite.com \u202Emoc.elgoog]", "google.com")]
        [InlineData("[https://badsite.com signin.example.net]", "signin.example.net")]
        [InlineData("[https://alice.github.io bob.github.io]", "bob.github.io")]
        [InlineData("[secondlife:///app/teleport/Ahern/1/2/3 secondlife.com]", "secondlife.com")]
        public void TextThatNamesAnotherSiteIsFlagged(string text, string claimed)
        {
            var match = SlUrlMatcher.FindAll(text)[0];
            var report = LinkSafety.Check(match, match.Label, text);
            Assert.True(report.Warnings.HasFlag(LinkWarnings.TextNamesAnotherSite));
            Assert.Equal(claimed, report.ClaimedSite);
            Assert.Contains(claimed, LinkSafety.Describe(report)[0]);
        }

        [Theory]
        [InlineData("[http://example.com a%EF%BF%BEb]")]
        [InlineData("[http://example.com a\uFFFEb]")]
        [InlineData("[http://example.com a\uFFFFb]")]
        [InlineData("[http://example.com a\uFDD0b]")]
        [InlineData("[http://example.com a\uD800b]")]
        [InlineData("[http://example.com \uDC00\uD83F\uDFFE]")]
        [InlineData("[http://example\uFFFE.com x]")]
        public void InvalidCharactersDoNotThrow(string text)
        {
            foreach (var match in SlUrlMatcher.FindAll(text))
            {
                var report = LinkSafety.Check(match, match.Label, text);
                Assert.Empty(report.ClaimedSite);
            }
        }

        [Fact]
        public void InvalidCharactersDoNotHideAClaimedSite()
        {
            const string text = "[https://badsite.com \uFFFE signin.example.net]";
            var match = SlUrlMatcher.FindAll(text)[0];
            Assert.Equal("signin.example.net", LinkSafety.Check(match, match.Label, text).ClaimedSite);
        }

        [Theory]
        [InlineData("[https://www.google.com/maps google.com]")]
        [InlineData("[https://google.com maps.google.com]")]
        [InlineData("[https://example.org My shop]")]
        [InlineData("[https://example.org Version 2.0 e.g. this one]")]
        [InlineData("[https://example.org write to me@google.com]")]
        [InlineData("[https://example.org example.org/google.com]")]
        [InlineData("[https://shop.example.co.uk example.co.uk]")]
        [InlineData("https://example.org/google.com")]
        [InlineData("https://example.org/?next=secondlife.com")]
        public void HonestLinksAreNotFlagged(string text)
        {
            var match = SlUrlMatcher.FindAll(text)[0];
            Assert.Equal(LinkWarnings.None, LinkSafety.Check(match, match.Label, text).Warnings);
        }

        [Theory]
        [InlineData("https://secondlife.com.evil.ru/", LinkWarnings.ImitatesSecondLife)]
        [InlineData("https://second-life-gifts.com/", LinkWarnings.ImitatesSecondLife)]
        [InlineData("https://sec0ndlife.com/", LinkWarnings.ImitatesSecondLife)]
        [InlineData("https://secondiife.com/", LinkWarnings.ImitatesSecondLife)]
        [InlineData("https://seconldife.com/", LinkWarnings.ImitatesSecondLife)]
        [InlineData("https://secondlif.com/", LinkWarnings.ImitatesSecondLife)]
        [InlineData("https://g\u043E\u043Egle.com/", LinkWarnings.LookalikeLetters)]
        [InlineData("https://secondlife.com@evil.ru/", LinkWarnings.NameBeforeHost)]
        [InlineData("http://192.168.1.1/reboot", LinkWarnings.LocalNetwork)]
        [InlineData("http://127.0.0.1:8080/", LinkWarnings.LocalNetwork)]
        [InlineData("http://[::1]/", LinkWarnings.LocalNetwork)]
        [InlineData("http://2130706433/", LinkWarnings.LocalNetwork)]
        [InlineData("https://b\u00FCcher.de/", LinkWarnings.None)]
        [InlineData("https://\u043F\u0440\u0438\u043C\u0435\u0440.\u0440\u0444/", LinkWarnings.None)]
        [InlineData("http://8.8.8.8:8000/;stream.mp3", LinkWarnings.None)]
        [InlineData("https://simhost-1.agni.secondlife.io:12043/cap/x", LinkWarnings.ScriptAnswers)]
        [InlineData("https://evil.ru%2F@secondlife.com/", LinkWarnings.NameBeforeHost)]
        public void SuspiciousAddressesAreFlagged(string url, LinkWarnings expected)
        {
            Assert.Equal(expected, LinkSafety.Check(url).Warnings);
        }

        [Fact]
        public void AnInternationalHostFoundInTextIsRead()
        {
            const string text = "https://g\u043E\u043Egle.com/x";
            var match = SlUrlMatcher.FindAll(text)[0];
            var report = LinkSafety.Check(match, match.Label, text);
            Assert.Equal("xn--ggle-55da.com", report.Host);
            Assert.Equal(LinkWarnings.LookalikeLetters, report.Warnings);
        }

        [Fact]
        public void AnEscapedSeparatorDoesNotMoveTheHost()
        {
            Assert.Null(LinkSafety.ParseWebAddress("https://evil.ru%2F.secondlife.com/"));
            Assert.Null(LinkSafety.ParseWebAddress("https://evil.ru%40secondlife.com/"));
        }

        [Fact]
        public void TheTrueAddressShowsTheAsciiHost()
        {
            Assert.Equal("https://xn--ggle-55da.com/x", LinkSafety.TrueAddress(new Uri("https://g\u043E\u043Egle.com/x")));
        }

        [Theory]
        [InlineData("a.b.example.com", "example.com")]
        [InlineData("a.b.example.co.uk", "example.co.uk")]
        [InlineData("alice.github.io", "alice.github.io")]
        [InlineData("x.alice.github.io", "alice.github.io")]
        [InlineData("10.0.0.1", "10.0.0.1")]
        [InlineData("localhost", "localhost")]
        public void OwnerDomainIsTheRegisteredPart(string host, string expected)
        {
            Assert.Equal(expected, LinkSafety.OwnerDomain(host));
        }
    }
}
