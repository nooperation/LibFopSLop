using System.Xml;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class GridStatusTests
{
    private const string Feed = """
        <?xml version="1.0" encoding="UTF-8"?>
        <feed xml:lang="en-US" xmlns="http://www.w3.org/2005/Atom">
          <title>Status</title>
          <entry>
            <published>2026-12-20T06:30:00-08:00</published>
            <updated>2026-12-24T08:00:00-08:00</updated>
            <link rel="alternate" type="text/html" href="https://elsewhere.example/incidents/a"/>
            <title>Old trouble</title>
            <content type="html">&lt;p&gt; &lt;small&gt;Dec 24&lt;/small&gt;&lt;br&gt; &lt;strong&gt;Resolved&lt;/strong&gt; - Fixed. &lt;/p&gt;</content>
          </entry>
          <entry>
            <published>2026-12-24T06:30:00-08:00</published>
            <updated>2026-12-24T07:00:00-08:00</updated>
            <link rel="alternate" type="text/html" href="https://status.secondlifegrid.net/incidents/b"/>
            <title>Inventory &amp;amp; logins</title>
            <content type="html">&lt;p&gt;&lt;strong&gt;NOTE&lt;/strong&gt;&lt;/p&gt; &lt;p&gt; &lt;small&gt;Dec &lt;var data-var='date'&gt;24&lt;/var&gt;, 07:00 PST&lt;/small&gt;&lt;br&gt; &lt;strong&gt;Investigating&lt;/strong&gt; - We don&amp;#39;t know yet. &lt;/p&gt; &lt;p&gt; &lt;small&gt;Dec 23&lt;/small&gt;&lt;br&gt; &lt;strong&gt;Resolved&lt;/strong&gt; - Earlier. &lt;/p&gt;</content>
          </entry>
        </feed>
        """;

    [Fact]
    public void CurrentTroubleComesFirstInPlainWords()
    {
        var entries = GridStatus.Parse(Feed);
        Assert.Equal(["Inventory & logins", "Old trouble"], entries.Select(entry => entry.Title));
        Assert.Equal("Investigating", entries[0].State);
        Assert.False(entries[0].IsOver);
        Assert.Equal("NOTE\nDec 24, 07:00 PST\nInvestigating - We don't know yet.\nDec 23\nResolved - Earlier.", entries[0].Text);
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 15, 0, 0, TimeSpan.Zero), entries[0].Updated);
        Assert.True(entries[1].IsOver);
    }

    [Fact]
    public void OnlyPagesOfTheStatusSiteAreOpened()
    {
        var entries = GridStatus.Parse(Feed);
        Assert.Equal("https://status.secondlifegrid.net/incidents/b", entries[0].Page?.AbsoluteUri);
        Assert.Null(entries[1].Page);
    }

    [Theory]
    [InlineData("<html></html>")]
    [InlineData("nothing")]
    [InlineData("<!DOCTYPE x [<!ENTITY e \"x\">]><feed xmlns=\"http://www.w3.org/2005/Atom\"/>")]
    public void AnythingElseIsRefused(string text)
    {
        Assert.Throws<XmlException>(() => GridStatus.Parse(text));
    }
}
