using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Protocol;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ExperienceProfileTests
    {
        [Theory]
        [InlineData("http://maps.secondlife.com/secondlife/London%20City%20Gateway/83/5/24", "London City Gateway", 83, 5, 24)]
        [InlineData("secondlife://Ahern/128/120/30", "Ahern", 128, 120, 30)]
        [InlineData("secondlife:///app/teleport/Dore/10/20/30", "Dore", 10, 20, 30)]
        [InlineData("Bondage/29/205", "Bondage", 29, 205, 0)]
        [InlineData("Ahern", "Ahern", 128, 128, 0)]
        public void LocationParsesSlurlsAndMapsUrls(string text, string region, double x, double y, double z)
        {
            Assert.True(ExperienceLocation.TryParse(text, out var location));
            Assert.Equal(new ExperienceLocation(region, x, y, z), location);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("https://example.com:8080/x")]
        public void LocationRejectsEmptyOrForeignText(string text)
        {
            Assert.False(ExperienceLocation.TryParse(text, out _));
        }

        [Fact]
        public void MetadataReadsMarketplaceAndLogo()
        {
            var logo = Guid.Parse("11111111-2222-3333-4444-555555555555");
            var xml = $"<llsd><map><key>marketplace</key><string>https://marketplace.example/item</string><key>logo</key><uuid>{logo:D}</uuid></map></llsd>";
            Assert.Equal(("https://marketplace.example/item", logo), ExperienceFields.Metadata(xml));
            Assert.Equal((string.Empty, Guid.Empty), ExperienceFields.Metadata("not xml"));
            Assert.Equal((string.Empty, Guid.Empty), ExperienceFields.Metadata(string.Empty));
        }

        [Theory]
        [InlineData(13, "General")]
        [InlineData(21, "Moderate")]
        [InlineData(42, "Adult")]
        [InlineData(0, "")]
        public void MaturityUsesSimulatorAccessBytes(int maturity, string expected)
        {
            Assert.Equal(expected, ExperienceFields.MaturityText(maturity));
        }

        [Fact]
        public void FieldReadersTolerateStringEncodings()
        {
            var id = Guid.NewGuid();
            var fields = new Dictionary<string, LlsdXml.Value>
            {
                ["agent_id"] = new LlsdXml.Scalar<string>(id.ToString("D")),
                ["properties"] = new LlsdXml.Scalar<string>("24"),
                ["maturity"] = new LlsdXml.Scalar<int>(21),
            };
            Assert.Equal(id, ExperienceFields.Uuid(fields, "agent_id"));
            Assert.Equal(24, ExperienceFields.Integer(fields, "properties"));
            Assert.Equal(21, ExperienceFields.Integer(fields, "maturity"));
            Assert.Equal(Guid.Empty, ExperienceFields.Uuid(fields, "group_id"));
        }

        [Fact]
        public void PermissionTextMatchesTheOfficialShortStrings()
        {
            Assert.Equal("Teleport", MainViewModel.ExperiencePermissionText(11));
            Assert.Equal("Environment", MainViewModel.ExperiencePermissionText(17));
            Assert.StartsWith("Unknown operation", MainViewModel.ExperiencePermissionText(99));
        }
    }
}
