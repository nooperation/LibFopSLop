namespace LibFopSLop.Avalonia.Tests
{
    public sealed class NotificationAreaTests
    {
        [Fact]
        public void TheTextSaysWhatIsUnreadAndFitsATip()
        {
            Assert.Equal("FopSLop Viewer: signed in", MainWindow.TrayText(isConnected: true, string.Empty));
            Assert.Equal("FopSLop Viewer: not signed in", MainWindow.TrayText(isConnected: false, string.Empty));
            Assert.Equal("FopSLop Viewer: 2 unread in Nearby.", MainWindow.TrayText(isConnected: true, "2 unread in Nearby."));
            Assert.Equal(127, MainWindow.TrayText(isConnected: true, new string('x', 300)).Length);
        }
    }
}
