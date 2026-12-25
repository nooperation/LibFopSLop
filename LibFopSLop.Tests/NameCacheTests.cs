using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class NameCacheTests : IDisposable
    {
        private static readonly Guid s_ann = new("11111111-0000-0000-0000-000000000001");
        private static readonly Guid s_ben = new("11111111-0000-0000-0000-000000000002");
        private static readonly Guid s_club = new("22222222-0000-0000-0000-000000000001");

        private readonly string _folder = Directory.CreateTempSubdirectory("libfopslop-names-").FullName;
        private readonly ManualClock _clock = new();

        private string File => Path.Combine(_folder, "deeper", "names.json");

        public void Dispose() => Directory.Delete(_folder, recursive: true);

        [Fact]
        public void NamesAreThereInTheNextSession()
        {
            var cache = new NameCache(_clock, File);
            cache.Add(new CachedAgentName(s_ann, "Ann", "Resident"));
            cache.Add(new CachedGroupName(s_club, "Club | \"é\""));
            cache.Add(new AvatarDisplayName(s_ann, "ann", "Änn", null), TimeSpan.FromMinutes(20));
            cache.Save();

            var next = Loaded();

            Assert.Equal("Ann", next.FindAgent(s_ann)?.FirstName);
            Assert.Equal("Club | \"é\"", next.FindGroup(s_club)?.Name);
            Assert.Equal("Änn", next.FindDisplayName(s_ann)?.DisplayName);
            Assert.Null(next.FindAgent(s_ben));
        }

        [Fact]
        public void OldNamesAreAskedForAgain()
        {
            var cache = new NameCache(_clock, File);
            cache.Add(new CachedAgentName(s_ann, "Ann", "Resident"));
            cache.Add(new AvatarDisplayName(s_ann, "ann", "Änn", null), TimeSpan.FromMinutes(20));
            cache.Save();

            _clock.Advance(TimeSpan.FromDays(1));
            var nextDay = Loaded();
            Assert.NotNull(nextDay.FindAgent(s_ann));
            Assert.Null(nextDay.FindDisplayName(s_ann));
            Assert.Equal("Änn", nextDay.FindDisplayName(s_ann, evenOld: true)?.DisplayName);

            // Saving without having asked again does not make them younger
            nextDay.Save();
            _clock.Advance(TimeSpan.FromDays(6.5));
            var nextWeek = Loaded();
            Assert.Null(nextWeek.FindAgent(s_ann));
            Assert.Null(nextWeek.FindDisplayName(s_ann, evenOld: true));
        }

        [Fact]
        public void TwoViewersKeepEachOthersNamesAndTheNewerWins()
        {
            var first = new NameCache(_clock, File);
            var second = new NameCache(_clock, File);
            first.Add(new CachedAgentName(s_ann, "Old", "Resident"));
            _clock.Advance(TimeSpan.FromMinutes(1));
            second.Add(new CachedAgentName(s_ann, "New", "Resident"));
            second.Add(new CachedAgentName(s_ben, "Ben", "Resident"));
            second.Save();
            first.Save();

            var next = Loaded();
            Assert.Equal(("New", "Ben"), (next.FindAgent(s_ann)?.FirstName, next.FindAgent(s_ben)?.FirstName));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(File)!));
        }

        [Fact]
        public void UnknownNamesAreNotKept()
        {
            var cache = new NameCache(_clock, File);
            cache.Add(new CachedAgentName(s_ann, "(???)", "(???)"));
            cache.Add(new CachedAgentName(s_ben, "Ben", "Resident"));
            cache.Save();

            Assert.Null(Loaded().FindAgent(s_ann));
        }

        [Theory]
        [InlineData("not json")]
        [InlineData("null")]
        [InlineData("""{"Agents":null}""")]
        [InlineData("""{"Agents":[{"Id":"11111111-0000-0000-0000-000000000001","First":"Ann","At":"2999-01-01T00:00:00+00:00"}]}""")]
        public void ADamagedFileGivesNoNames(string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File, text);

            Assert.Null(Loaded().FindAgent(s_ann));
        }

        private NameCache Loaded()
        {
            var cache = new NameCache(_clock, File);
            cache.Load();
            return cache;
        }
    }
}
