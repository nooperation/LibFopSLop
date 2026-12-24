using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.Views;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class UrlRulesTests
    {
        private static UrlRule Rule(string text, bool allow, UrlUse use = UrlUse.Music) => UrlRules.Parse(text, allow, use)!;

        private static UrlVerdict Evaluate(string url, UrlUse use, params UrlRule[] rules) => UrlRules.Evaluate(rules, new Uri(url), use);

        [Fact]
        public void NoRuleAsks()
        {
            Assert.Equal(UrlVerdict.Ask, Evaluate("http://example.com/", UrlUse.Music));
        }

        [Fact]
        public void ADomainRuleCoversNamesUnderItOnly()
        {
            var rule = Rule("example.com", allow: false);
            Assert.Equal(UrlVerdict.Block, Evaluate("https://a.b.example.com:8000/x", UrlUse.Music, rule));
            Assert.Equal(UrlVerdict.Ask, Evaluate("https://notexample.com/", UrlUse.Music, rule));
            Assert.Equal(UrlVerdict.Ask, Evaluate("https://example.com.evil.org/", UrlUse.Music, rule));
            Assert.Equal(UrlVerdict.Ask, Evaluate("https://example.com@evil.org/", UrlUse.Music, rule));
        }

        [Fact]
        public void AnAddressRuleCoversThatAddressOnly()
        {
            var rule = Rule("http://Example.com:80/Stream?x=1", allow: true);
            Assert.Equal(UrlVerdict.Allow, Evaluate("http://example.com/Stream?x=1#top", UrlUse.Music, rule));
            Assert.Equal(UrlVerdict.Ask, Evaluate("http://example.com/stream?x=1", UrlUse.Music, rule));
            Assert.Equal(UrlVerdict.Ask, Evaluate("http://example.com/Stream?x=2", UrlUse.Music, rule));
            Assert.Equal(UrlVerdict.Ask, Evaluate("https://example.com/Stream?x=1", UrlUse.Music, rule));
        }

        [Fact]
        public void AllowCoversOneUseAndBlockCoversAll()
        {
            Assert.Equal(UrlVerdict.Ask, Evaluate("http://example.com/", UrlUse.RequestedPage, Rule("example.com", allow: true)));
            Assert.Equal(UrlVerdict.Block, Evaluate("http://example.com/", UrlUse.RequestedPage, Rule("example.com", allow: false)));
        }

        [Fact]
        public void TheMostSpecificRuleDecides()
        {
            var blockDomain = Rule("example.com", allow: false);
            var allowHost = Rule("radio.example.com", allow: true);
            var blockAddress = Rule("http://radio.example.com/log", allow: false);
            Assert.Equal(UrlVerdict.Allow, Evaluate("http://radio.example.com/play", UrlUse.Music, blockDomain, allowHost, blockAddress));
            Assert.Equal(UrlVerdict.Block, Evaluate("http://radio.example.com/log", UrlUse.Music, blockDomain, allowHost, blockAddress));
            Assert.Equal(UrlVerdict.Block, Evaluate("http://www.example.com/", UrlUse.Music, blockDomain, allowHost, blockAddress));
        }

        [Fact]
        public void ANewAnswerReplacesTheOldOne()
        {
            var rules = new List<UrlRule>();
            UrlRules.Add(rules, Rule("example.com", allow: true, UrlUse.Music));
            UrlRules.Add(rules, Rule("example.com", allow: true, UrlUse.WebLink));
            Assert.Equal(2, rules.Count);
            UrlRules.Add(rules, Rule("example.com", allow: false));
            Assert.False(Assert.Single(rules).Allow);
            UrlRules.Add(rules, Rule("example.com", allow: true));
            Assert.True(Assert.Single(rules).Allow);
        }

        [Theory]
        [InlineData("*.Example.com", UrlRuleScope.Domain, "example.com")]
        [InlineData("https://example.com/", UrlRuleScope.Domain, "example.com")]
        [InlineData("10.0.0.1:8000", UrlRuleScope.Domain, "10.0.0.1")]
        [InlineData("https://example.com/a", UrlRuleScope.Address, "https://example.com/a")]
        public void TypedRulesAreRead(string text, UrlRuleScope scope, string pattern)
        {
            var rule = UrlRules.Parse(text, allow: false, UrlUse.Music);
            Assert.NotNull(rule);
            Assert.Equal(scope, rule.Scope);
            Assert.Equal(pattern, rule.Pattern);
        }

        [Theory]
        [InlineData("")]
        [InlineData("two words")]
        [InlineData("ftp://example.com/x")]
        [InlineData("example.com/path")]
        public void UnusableRulesAreRefused(string text)
        {
            Assert.Null(UrlRules.Parse(text, allow: false, UrlUse.Music));
        }

        [Fact]
        public void AnswersRememberANarrowAllowAndAWideBlock()
        {
            var address = new Uri("https://a.radio.example.com:8000/stream#x");
            var request = new UrlPermissionRequest(address, UrlUse.Music, LinkSafety.Check(address.AbsoluteUri), "", "", "");
            UrlPermissionAnswer Answer(UrlPermissionChoice choice, bool stop = false) => UrlPermissionWindow.CreateAnswer(request, choice, stop);

            Assert.Equal(new UrlPermissionAnswer(true, null, false), Answer(UrlPermissionChoice.Allow));
            Assert.Equal(new UrlPermissionAnswer(false, null, false), Answer(UrlPermissionChoice.Block, stop: true));
            Assert.Equal("a.radio.example.com", Answer(UrlPermissionChoice.AllowDomain).Rule!.Pattern);
            Assert.Equal("example.com", Answer(UrlPermissionChoice.BlockDomain).Rule!.Pattern);
            Assert.Equal("https://a.radio.example.com:8000/stream", Answer(UrlPermissionChoice.AllowAddress).Rule!.Pattern);
            Assert.False(Answer(UrlPermissionChoice.BlockAddress).Allowed);
            Assert.True(Answer(UrlPermissionChoice.AllowAddress, stop: true).StopAsking);
        }

        [Fact]
        public void CopiedTextDropsTheBadges()
        {
            var official = LinkMarks.For(LinkSafety.Check("https://secondlife.com/"));
            var warning = LinkMarks.For(LinkSafety.Check("https://secondlife.com.evil.ru/"));
            Assert.NotEmpty(official);
            Assert.NotEmpty(warning);
            Assert.NotEqual(official, warning);
            Assert.Empty(LinkMarks.For(LinkSafety.Check("https://example.org/")));
            Assert.Equal("see https://a.b and \u2713 SL \u26A0", LinkMarks.Remove($"see {official} https://a.b and {warning} \u2713 SL \u26A0"));
        }
    }
}
