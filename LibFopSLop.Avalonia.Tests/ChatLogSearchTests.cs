using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ChatLogSearchTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "fopslop-log-search-" + Guid.NewGuid().ToString("N"));

        public ChatLogSearchTests()
        {
            Directory.CreateDirectory(_folder);
            File.WriteAllLines(Path.Combine(_folder, "2026-01-02 - Nearby.log"), ["one", "the Lamp is here", "three"]);
            File.WriteAllLines(Path.Combine(_folder, "2026-03-04 - Fans - Club.log"), ["a lamp", "nothing"]);
            File.WriteAllLines(Path.Combine(_folder, "notes.log"), ["a lamp that is not a transcript"]);
        }

        public void Dispose() => Directory.Delete(_folder, recursive: true);

        [Fact]
        public void Search_FindsEveryTranscript_NewestFirst()
        {
            var result = ChatLogSearch.Search(_folder, "LAMP", CancellationToken.None);

            Assert.Equal(["Fans - Club", "Nearby"], result.Hits.Select(hit => hit.Conversation));
            Assert.Equal([1, 2], result.Hits.Select(hit => hit.LineNumber));
            Assert.Equal(2, result.FilesRead);
            Assert.False(result.Truncated);
        }

        [Fact]
        public void Search_StopsAtTheLimit()
        {
            Assert.True(ChatLogSearch.Search(_folder, "lamp", CancellationToken.None, maximumHits: 1) is { Truncated: true, Hits.Count: 1 });
        }

        [Fact]
        public void Search_MissingFolder_FindsNothing()
        {
            Assert.Empty(ChatLogSearch.Search(Path.Combine(_folder, "absent"), "lamp", CancellationToken.None).Hits);
        }

        [Fact]
        public void ReadContext_PointsAtTheHit()
        {
            var hit = ChatLogSearch.Search(_folder, "here", CancellationToken.None).Hits.Single();

            var (text, offset) = ChatLogSearch.ReadContext(hit, linesAround: 1);

            Assert.Equal("one\nthe Lamp is here\nthree", text);
            Assert.Equal(hit.Line, text.Substring(offset, hit.Line.Length));
        }
    }
}
