using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ChatLogImportTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "chat-import-" + Guid.NewGuid().ToString("N"));

        public ChatLogImportTests()
        {
            Directory.CreateDirectory(Source);
        }

        private string Source => Path.Combine(_root, "source");

        private string Target => Path.Combine(_root, "target");

        public void Dispose()
        {
            ChatLogService.Flush();
            Directory.Delete(_root, recursive: true);
        }

        [Theory]
        [InlineData("chat", "Nearby")]
        [InlineData("chat-2026-12-05", "Nearby")]
        [InlineData("some_body", "some.body")]
        [InlineData("some_body-2026-12", "some.body")]
        [InlineData("newcomer77", "newcomer77")]
        [InlineData("Tom_s Boats (group)", "Tom's Boats")]
        [InlineData("Unknown_ Group (group)", "Unknown_ Group")]
        [InlineData("Ann Lee Conference 2010_11_19 03_43 f0f4", "Ann Lee Conference 2010_11_19 03_43 f0f4")]
        public void AFileNameGivesTheTitleUsedHere(string file, string title)
        {
            Assert.Equal(title, ChatLogImport.TitleOf(file, "Nearby", ["Tom's Boats"]));
        }

        [Fact]
        public void EveryFormOfTheTimeIsReadAndIndentedLinesGoOn()
        {
            var undated = 0;
            var lines = ChatLogImport.Read(
                new StringReader("no date yet\n[3:00]  nor here\n[2009/11/20 3:01]  Ann: one\n two\n[4:05 PM]  Ann: three\n[2009/11/21 12:30 AM]  Ann: four\nplain\n[2009/13/40 1:00]  Ann: bad\n"),
                () => undated++).ToList();

            Assert.Equal(3, undated);
            Assert.Equal(["Ann: one" + Environment.NewLine + "two", "Ann: three", "Ann: four", "plain"], lines.Select(line => line.Text));
            Assert.Equal(GridClock.ToLocal(new DateTime(2009, 11, 20, 3, 1, 0)), lines[0].LocalTime);
            Assert.Equal(GridClock.ToLocal(new DateTime(2009, 11, 20, 16, 5, 0)), lines[1].LocalTime);
            Assert.Equal(GridClock.ToLocal(new DateTime(2009, 11, 21, 0, 30, 0)), lines[2].LocalTime);
        }

        [Fact]
        public async Task ChatsAreAddedOnceAndCanBeReadAndSearched()
        {
            File.WriteAllText(Path.Combine(Source, "some_body.txt"), "[2020/06/01 12:00]  Some Body: hi\n[2020/06/01 12:00]  Some Body: hi\n[2020/06/03 12:00]  Me: a pelican\n more\n");
            File.WriteAllText(Path.Combine(Source, "teleport_history.txt"), "[2020/06/01 12:00]  no chat\n");
            var own = ChatLogService.BuildLogPath(Target, "some.body", GridClock.ToLocal(new DateTime(2020, 6, 3, 12, 0, 0)));
            Directory.CreateDirectory(Target);
            File.WriteAllText(own, "2020-06-03 01:00:00 Me: from here" + Environment.NewLine);

            var first = await RunAsync();
            var second = await RunAsync();

            Assert.Equal((1, 3, 0), (first.Files, first.Added, first.Known));
            Assert.Equal((1, 0, 3), (second.Files, second.Added, second.Known));
            Assert.Equal("Me: from here", ChatLogService.ReadTail(own)[0].Text);
            Assert.Equal(4, ChatLogService.ReadTranscript(Target, title => ChatLogNames.IsOf(title, "Some Body")).Count);
            Assert.Single(ChatLogSearch.Search(Target, "pelican", CancellationToken.None).Hits);
        }

        [Fact]
        public void OnlyFoldersOfAccountsWithChatsAreFoundAndAlsoAFolderNamedInTheSettings()
        {
            var elsewhere = Path.Combine(_root, "elsewhere");
            Account("ann_lee", string.Empty);
            File.WriteAllText(Path.Combine(_root, "Viewer", "ann_lee", "chat.txt"), "x");
            Account("bob", $"<key>InstantMessageLogPath</key><map><key>Comment</key><string>c</string><key>Value</key><string>{elsewhere}</string></map>");
            Directory.CreateDirectory(Path.Combine(elsewhere, "bob"));
            File.WriteAllText(Path.Combine(elsewhere, "bob", "ann_lee.txt"), "x");
            Account("empty", "<broken");

            Assert.Equal(["ann_lee", "bob"], ChatLogImport.Find(_root).Select(source => source.Account).Order());
        }

        private void Account(string name, string settings)
        {
            var folder = Path.Combine(_root, "Viewer", name);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "settings_per_account.xml"), $"<llsd><map>{settings}</map></llsd>");
        }

        private Task<ChatLogImportResult> RunAsync() => ChatLogImport.RunAsync(Source, Target, "Nearby", [], null, CancellationToken.None);
    }
}
