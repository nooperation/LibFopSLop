namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ChatLinkDispatchTests
    {
        [Theory]
        [InlineData("", "this_is_fallbacktopic")]
        [InlineData("fs_preferences", "fs_preferences")]
        [InlineData("my%20topic", "my%20topic")]
        [InlineData("a~b/c", "a%7Eb%2Fc")]
        public void HelpLinksUseTheOfficialHelpUrlFormat(string topic, string expectedTopic)
        {
            // HelpURLFormat https://viewer-help.secondlife.com/[LANGUAGE]/[CHANNEL]/[VERSION]/[TOPIC][DEBUG_MODE],
            // the topic escaped with only RFC 3986 unreserved characters minus the tilde kept.
            var url = MainWindow.HelpUrl(topic);

            Assert.Equal("https://viewer-help.secondlife.com/en/LibFopSLop/26.5.0/" + expectedTopic, url);
        }
    }
}
