using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Tests
{
    // Cases from the official parser tests, newview/tests/llslurl_test.cpp.
    public sealed class SlUrlTests
    {
        [Theory]
        [InlineData("https://slurl.com/secondlife/myregion", "myregion", 128f, 128f, 0f)]
        [InlineData("https://maps.secondlife.com/secondlife/myregion/1/2/3", "myregion", 1f, 2f, 3f)]
        [InlineData("secondlife://myregion", "myregion", 128f, 128f, 0f)]
        [InlineData("secondlife://myregion/1/2/3", "myregion", 1f, 2f, 3f)]
        [InlineData("/myregion/1/2/3", "myregion", 1f, 2f, 3f)]
        [InlineData("my region/1/2/3", "my region", 1f, 2f, 3f)]
        [InlineData("secondlife:///secondlife/myregion/1/2/3", "myregion", 1f, 2f, 3f)]
        [InlineData("secondlife://Burning%20Life%20(Hyper)/27/210/30", "Burning Life (Hyper)", 27f, 210f, 30f)]
        public void LocationUrlsResolveToRegionAndPosition(string text, string region, float x, float y, float z)
        {
            var slurl = SlUrl.Parse(text);
            Assert.Equal(SlUrlType.Location, slurl.Type);
            Assert.Equal(region, slurl.Region);
            Assert.Equal(new Vector3(x, y, z), slurl.Position);
            Assert.Equal(SlUrl.MainGrid, slurl.Grid);
        }

        [Fact]
        public void SpecialAndEmptyForms()
        {
            Assert.Equal(SlUrlType.LastLocation, SlUrl.Parse("").Type);
            Assert.Equal(SlUrlType.LastLocation, SlUrl.Parse("last").Type);
            Assert.Equal(SlUrlType.HomeLocation, SlUrl.Parse("home").Type);
            Assert.Equal(SlUrlType.Empty, SlUrl.Parse("secondlife://").Type);
            Assert.Equal(SlUrlType.Empty, SlUrl.Parse("secondlife:///").Type);
        }

        [Fact]
        public void AppUrlsSplitCommandPathAndQuery()
        {
            var app = SlUrl.Parse("secondlife:///app/foo/bar?12345", "FooBar");
            Assert.Equal(SlUrlType.App, app.Type);
            Assert.Equal("foo", app.AppCommand);
            Assert.Equal(["bar"], app.AppPath);
            Assert.Equal("12345", app.AppQuery);
            Assert.Equal("FooBar", app.Grid);

            var aditi = SlUrl.Parse("secondlife://Aditi/app/foo/bar?12345");
            Assert.Equal(SlUrlType.App, aditi.Type);
            Assert.Equal("Aditi", aditi.Grid);

            var grid = SlUrl.Parse("https://my.grid.com/app/foo/bar?12345", "my.grid.com");
            Assert.Equal(SlUrlType.App, grid.Type);
            Assert.Equal("foo", grid.AppCommand);

            var located = SlUrl.Parse("https://my.grid.com/region/my%20region/1/2/3", "my.grid.com");
            Assert.Equal(SlUrlType.Location, located.Type);
            Assert.Equal("my region", located.Region);
            Assert.Equal("my region/1/2/3", located.LocationString);
            Assert.Equal("my.grid.com", located.Grid);

            var objectIm = SlUrl.Parse("secondlife:///app/objectim/7bcd7864-da6b-e43f-4486-91d28a28d95b?name=Ball%20Thing&slurl=Ahern/1/2/3");
            Assert.Equal("objectim", objectIm.AppCommand);
            Assert.Equal("Ball Thing", objectIm.AppQueryMap["name"]);
            Assert.Equal("Ahern/1/2/3", objectIm.AppQueryMap["slurl"]);
        }

        [Theory]
        [InlineData("https://example.com/app/foo")]
        [InlineData("https://maps.secondlife.com/secondlife/Ahern/300/1/1")]
        [InlineData("https://maps.secondlife.com/other/Ahern")]
        public void WebAddressesAndOutOfRangeLocationsAreNotSlurls(string text)
        {
            Assert.Equal(SlUrlType.Invalid, SlUrl.Parse(text).Type);
        }

        [Fact]
        public void TextWithoutASchemeIsARegionName()
        {
            // The official parser puts the map address in front of anything without "://" (llslurl.cpp:72-96), so even a
            // mailto: address parses as a region; the viewer opens e-mail links before it asks the parser.
            var parsed = SlUrl.Parse("mailto:someone@example.com");
            Assert.Equal(SlUrlType.Location, parsed.Type);
            Assert.Equal("mailto:someone@example.com", parsed.Region);
        }

        [Fact]
        public void UriEscapingRoundTripsUtf8()
        {
            Assert.Equal("caf%C3%A9%20bar", SlUri.Escape("café bar", "abcdefghijklmnopqrstuvwxyz"));
            Assert.Equal("café bar", SlUri.Unescape("caf%C3%A9%20bar"));
            Assert.Equal("100%", SlUri.Unescape("100%"));
            Assert.Equal("a+b", SlUri.Unescape("a+b"));
        }
    }
}
